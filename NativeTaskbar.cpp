#include "NativeTaskbar.h"
#include "NativeMainSupport.h"
#include <dwmapi.h>
#include <oleacc.h>
#include <uiautomationclient.h>
#include <psapi.h>
#include <algorithm>
#include <atomic>
#include <memory>
#include <mutex>
#include <optional>
#include <string_view>
#include <vector>

namespace {
template<class T>
using ComPtr = std::unique_ptr<T, void (*)(T*)>;

template<class T>
ComPtr<T> own(T* value) {
    return {value, [](T* ptr) { ptr->Release(); }};
}

struct Variant {
    VARIANT value{};
    ~Variant() { VariantClear(&value); }
};

VARIANT child_id(LONG id) {
    VARIANT child{};
    child.vt = VT_I4;
    child.lVal = id;
    return child;
}

struct TargetWindow {
    HWND window = nullptr;
    DWORD pid = 0;
    std::wstring title;
    std::wstring exe_name;
    bool is_folder = false;
};

struct Button {
    RECT rect;
    HWND bar;
    std::wstring name;
    HWND classic_list = nullptr;
    LONG child = 0;
    HWND target = nullptr;
    DWORD pid = 0;
    std::wstring title;
    std::wstring exe_name;
    bool is_folder = false;
    std::wstring skip;
};

struct Click {
    Button button;
    POINT point;
    bool force_kill = false;
};

std::mutex cache_lock;
std::vector<RECT> taskbar_rects;
std::vector<Button> buttons;
std::optional<Click> pending;
std::optional<Button> button_down;
std::atomic<bool> enabled{false};
std::atomic<bool> pointer_inside{false};
DWORD rects_updated, last_signal;
bool swallow_up, down_ctrl;
HANDLE scan_event, stop_event, worker;
HHOOK mouse_hook;
HWINEVENTHOOK visibility_hook, name_hook;
taskbar::Report report_status;

bool equal(std::wstring_view a, std::wstring_view b) {
    return a.size() == b.size() && (a.empty() ||
        CompareStringOrdinal(a.data(), static_cast<int>(a.size()), b.data(), static_cast<int>(b.size()), TRUE) == CSTR_EQUAL);
}

bool ends_with(std::wstring_view text, std::wstring_view end) {
    return text.size() >= end.size() && equal(text.substr(text.size() - end.size()), end);
}

bool space(wchar_t ch) {
    return ch == L' ' || (ch >= L'\t' && ch <= L'\r') || ch == L'\u00a0' || ch == L'\u3000';
}

std::wstring_view trim(std::wstring_view value) {
    while (!value.empty() && space(value.front())) value.remove_prefix(1);
    while (!value.empty() && space(value.back())) value.remove_suffix(1);
    return value;
}

std::wstring visible_text(std::wstring_view text) {
    std::wstring result;
    for (wchar_t ch : trim(text)) {
        if (ch != L'\u200e' && ch != L'\u200f' && ch != L'\ufeff' && !(ch >= L'\u202a' && ch <= L'\u202e'))
            result.push_back(ch);
    }
    return std::wstring(trim(result));
}

bool generic(std::wstring_view title) {
    for (auto name : {L"文件资源管理器", L"快速访问", L"File Explorer", L"Quick access",
        L"Windows 资源管理器", L"Windows Explorer", L"Explorer"}) {
        if (equal(title, name)) return true;
    }
    return false;
}

bool dash(wchar_t ch) { return ch == L'-' || ch == L'–' || ch == L'—'; }

struct GroupSuffix {
    size_t offset = 0;
    int count = 0;
    bool separated = false;
};

GroupSuffix group_suffix(std::wstring_view value) {
    for (std::wstring_view label : {L"个运行窗口", L"running windows", L"running window"}) {
        if (!ends_with(value, label)) continue;
        auto prefix = trim(value.substr(0, value.size() - label.size()));
        size_t start = prefix.size();
        while (start && prefix[start - 1] >= L'0' && prefix[start - 1] <= L'9') --start;
        if (start == prefix.size() || (start && !space(prefix[start - 1]) && !dash(prefix[start - 1]))) continue;
        int count = 0;
        for (auto digit : prefix.substr(start)) count = std::min(201, count * 10 + digit - L'0');
        size_t offset = static_cast<size_t>(prefix.data() - value.data()) + start;
        while (offset && space(value[offset - 1])) --offset;
        bool separated = offset && dash(value[offset - 1]);
        if (separated) {
            --offset;
            while (offset && space(value[offset - 1])) --offset;
        }
        return {offset, count, separated};
    }
    return {};
}

std::wstring normalize(std::wstring_view input) {
    auto text = visible_text(input);
    auto value = std::wstring_view(text);
    while (!value.empty()) {
        const auto old_size = value.size();
        auto suffix = group_suffix(value);
        if (suffix.count == 1 && suffix.separated) value = trim(value.substr(0, suffix.offset));
        for (std::wstring_view end : {L" - 文件资源管理器", L" - File Explorer", L" - Windows 资源管理器", L" - Windows Explorer"}) {
            if (ends_with(value, end)) { value = trim(value.substr(0, value.size() - end.size())); break; }
        }
        for (std::wstring_view start : {L"文件资源管理器 - ", L"File Explorer - ", L"文件资源管理器: ", L"File Explorer: "}) {
            if (value.size() > start.size() && equal(value.substr(0, start.size()), start)) {
                value = trim(value.substr(start.size()));
                break;
            }
        }
        if (value.size() == old_size) break;
    }
    return std::wstring(value);
}

std::wstring_view leaf(std::wstring_view value) {
    while (!value.empty() && value.back() == L'\\') value.remove_suffix(1);
    auto pos = value.find_last_of(L'\\');
    return pos == value.npos ? std::wstring_view{} : trim(value.substr(pos + 1));
}

std::wstring_view exe_stem(std::wstring_view exe) {
    return ends_with(exe, L".exe") ? exe.substr(0, exe.size() - 4) : exe;
}

bool ends_with_app_label(std::wstring_view title, std::wstring_view label) {
    if (label.empty() || title.size() <= label.size() + 3) return false;
    size_t pos = title.size() - label.size();
    return equal(title.substr(pos), label) && space(title[pos - 1]) && dash(title[pos - 2]) && space(title[pos - 3]);
}

bool is_protected_process(std::wstring_view exe) {
    for (auto name : {L"explorer.exe", L"System", L"Registry", L"Idle", L"smss.exe", L"csrss.exe", L"wininit.exe",
        L"services.exe", L"lsass.exe", L"winlogon.exe", L"dwm.exe", L"sihost.exe", L"taskhostw.exe",
        L"SearchHost.exe", L"SearchApp.exe", L"StartMenuExperienceHost.exe", L"ShellExperienceHost.exe",
        L"ShellHost.exe", L"TextInputHost.exe", L"LockApp.exe", L"RuntimeBroker.exe", L"dllhost.exe",
        L"ApplicationFrameHost.exe"}) {
        if (equal(exe, name)) return true;
    }
    return false;
}

bool matches_app_candidate(const TargetWindow& item, std::wstring_view raw_base) {
    auto clean_title = visible_text(item.title);
    return equal(raw_base, clean_title) || ends_with_app_label(clean_title, raw_base)
        || equal(exe_stem(item.exe_name), raw_base);
}

void assign_target(Button& button, const TargetWindow& item) {
    button.target = item.window;
    button.pid = item.pid;
    button.title = item.title;
    button.exe_name = item.exe_name;
    button.is_folder = item.is_folder;
}

void match_target(Button& button, const std::vector<TargetWindow>& targets) {
    auto raw = visible_text(button.name);
    auto suffix = group_suffix(raw);
    auto raw_base = trim(suffix.count >= 1 && suffix.separated
        ? std::wstring_view(raw).substr(0, suffix.offset) : std::wstring_view(raw));
    size_t folder_count = std::count_if(targets.begin(), targets.end(), [](const TargetWindow& w) { return w.is_folder; });
    if (suffix.count > 1) {
        bool known_group = generic(raw_base) || std::any_of(targets.begin(), targets.end(), [&](const TargetWindow& item) {
            return item.is_folder ? equal(normalize(item.title), normalize(raw_base)) : matches_app_candidate(item, raw_base);
        });
        if (known_group) button.skip = L"按钮 [" + raw + L"] 为合并分组，按规则跳过";
        return;
    }

    auto label = normalize(raw);
    if (!label.empty() && folder_count > 0) {
        auto label_leaf = leaf(label);
        const TargetWindow* target = nullptr;
        size_t matches = 0;
        bool is_generic = generic(label);
        for (const auto& item : targets) {
            if (!item.is_folder) continue;
            auto name = normalize(item.title);
            auto name_leaf = leaf(name);
            if (is_generic ? folder_count == 1 || generic(name)
                : equal(raw, visible_text(item.title)) || equal(name, label)
                  || (!label_leaf.empty() && equal(name, label_leaf))
                  || (!name_leaf.empty() && equal(name_leaf, label))) {
                target = &item;
                ++matches;
            }
        }
        if (matches == 1 && (!is_generic || folder_count == 1 || suffix.count != 1)) {
            assign_target(button, *target);
            return;
        }
        if (matches > 1) {
            button.skip = L"存在 " + std::to_wstring(matches) + L" 个同名文件夹 [" + label + L"]，按规则跳过";
            return;
        }
        if (is_generic && folder_count > 1) {
            button.skip = L"按钮 [" + label + L"] 为通用分组图标（当前打开 "
                + std::to_wstring(folder_count) + L" 个文件夹），按规则跳过";
            return;
        }
    }

    if (raw_base.empty()) return;
    const TargetWindow* target = nullptr;
    size_t matches = 0;
    for (const auto& item : targets) {
        if (item.is_folder) continue;
        auto clean_title = visible_text(item.title);
        if (equal(raw, clean_title) || equal(raw_base, clean_title)) {
            target = &item;
            ++matches;
        }
    }
    if (matches == 1) {
        assign_target(button, *target);
        return;
    }
    if (matches > 1) {
        button.skip = L"存在 " + std::to_wstring(matches) + L" 个同名窗口 [" + std::wstring(raw_base) + L"]，按规则跳过";
        return;
    }

    for (const auto& item : targets) {
        if (item.is_folder) continue;
        auto clean_title = visible_text(item.title);
        if (ends_with_app_label(clean_title, raw_base) || equal(exe_stem(item.exe_name), raw_base)) {
            target = &item;
            ++matches;
        }
    }
    if (matches == 1) assign_target(button, *target);
    else if (matches > 1) button.skip = L"存在 " + std::to_wstring(matches) + L" 个同程序窗口 [" + std::wstring(raw_base) + L"]，按规则跳过";
}

bool class_is(HWND window, const wchar_t* expected) {
    wchar_t name[64]{};
    return GetClassNameW(window, name, 64) && lstrcmpW(name, expected) == 0;
}

bool is_folder(HWND window) {
    return class_is(window, L"CabinetWClass") || class_is(window, L"ExploreWClass");
}

std::wstring window_title(HWND window) {
    wchar_t text[512]{};
    GetWindowTextW(window, text, 512);
    return std::wstring(trim(text));
}

std::wstring process_exe_name(DWORD pid) {
    HANDLE process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
    if (!process) return {};
    std::wstring path;
    wchar_t buffer[MAX_PATH];
    DWORD size = ARRAYSIZE(buffer);
    if (QueryFullProcessImageNameW(process, 0, buffer, &size)) path.assign(buffer, size);
    else if (GetLastError() == ERROR_INSUFFICIENT_BUFFER) {
        std::wstring long_path(32768, L'\0');
        size = static_cast<DWORD>(long_path.size());
        if (QueryFullProcessImageNameW(process, 0, long_path.data(), &size)) path.assign(long_path.data(), size);
    }
    CloseHandle(process);
    return path.empty() ? std::wstring{} : std::wstring(main_support::basename(path));
}

struct UwpChildSearch {
    DWORD host_pid = 0;
    DWORD child_pid = 0;
    std::wstring exe_name;
};

BOOL CALLBACK find_uwp_child(HWND child, LPARAM context) {
    auto& search = *reinterpret_cast<UwpChildSearch*>(context);
    DWORD pid = 0;
    GetWindowThreadProcessId(child, &pid);
    if (!pid || pid == search.host_pid || pid == GetCurrentProcessId()) return TRUE;
    auto exe = process_exe_name(pid);
    if (exe.empty() || is_protected_process(exe)) return TRUE;
    search.child_pid = pid;
    search.exe_name = std::move(exe);
    return FALSE;
}

bool resolve_uwp_child_pid(HWND frame, DWORD host_pid, DWORD& out_pid, std::wstring& out_exe) {
    UwpChildSearch search{host_pid};
    EnumChildWindows(frame, find_uwp_child, reinterpret_cast<LPARAM>(&search));
    if (!search.child_pid) return false;
    out_pid = search.child_pid;
    out_exe = std::move(search.exe_name);
    return true;
}

bool is_shell_window(HWND window) {
    for (auto cls : {L"Shell_TrayWnd", L"Shell_SecondaryTrayWnd", L"Progman", L"WorkerW",
        L"NotifyIconOverflowWindow", L"TaskListThumbnailWnd"}) {
        if (class_is(window, cls)) return true;
    }
    return false;
}

BOOL CALLBACK collect_bar(HWND window, LPARAM context) {
    if (IsWindowVisible(window) && (class_is(window, L"Shell_TrayWnd") || class_is(window, L"Shell_SecondaryTrayWnd")))
        reinterpret_cast<std::vector<HWND>*>(context)->push_back(window);
    return TRUE;
}

BOOL CALLBACK collect_target(HWND window, LPARAM context) {
    if (!IsWindowVisible(window)) return TRUE;
    auto title = window_title(window);
    if (title.empty()) return TRUE;
    auto* targets = reinterpret_cast<std::vector<TargetWindow>*>(context);
    if (is_folder(window)) {
        DWORD pid = 0;
        GetWindowThreadProcessId(window, &pid);
        targets->push_back({window, pid, std::move(title), L"explorer.exe", true});
        return TRUE;
    }
    LONG_PTR ex_style = GetWindowLongPtrW(window, GWL_EXSTYLE);
    if ((ex_style & WS_EX_TOOLWINDOW) != 0) return TRUE;
    if (GetWindow(window, GW_OWNER) && (ex_style & WS_EX_APPWINDOW) == 0) return TRUE;
    DWORD cloaked = 0;
    if (SUCCEEDED(DwmGetWindowAttribute(window, DWMWA_CLOAKED, &cloaked, sizeof(cloaked))) && cloaked) return TRUE;
    if (is_shell_window(window)) return TRUE;
    DWORD pid = 0;
    GetWindowThreadProcessId(window, &pid);
    if (!pid || pid == GetCurrentProcessId()) return TRUE;
    auto exe = process_exe_name(pid);
    if (equal(exe, L"ApplicationFrameHost.exe") || class_is(window, L"ApplicationFrameWindow")) {
        DWORD child_pid = 0;
        std::wstring child_exe;
        if (!resolve_uwp_child_pid(window, pid, child_pid, child_exe)) return TRUE;
        pid = child_pid;
        exe = std::move(child_exe);
    }
    if (exe.empty() || is_protected_process(exe)) return TRUE;
    targets->push_back({window, pid, std::move(title), std::move(exe), false});
    return TRUE;
}

HWND find_task_list(HWND bar) {
    HWND rebar = FindWindowExW(bar, nullptr, L"ReBarWindow32", nullptr);
    HWND switcher = rebar ? FindWindowExW(rebar, nullptr, L"MSTaskSwWClass", nullptr) : nullptr;
    HWND list = switcher ? FindWindowExW(switcher, nullptr, L"MSTaskListWClass", nullptr) : nullptr;
    HWND worker_window = list ? nullptr : FindWindowExW(bar, nullptr, L"WorkerW", nullptr);
    return worker_window ? FindWindowExW(worker_window, nullptr, L"MSTaskListWClass", nullptr) : list;
}

ComPtr<IAccessible> accessible_client(HWND window) {
    const GUID iid = {0x618736e0,0x3c3d,0x11cf,{0x81,0x0c,0x00,0xaa,0x00,0x38,0x9b,0x71}};
    IAccessible* acc = nullptr;
    AccessibleObjectFromWindow(window, OBJID_CLIENT, iid, reinterpret_cast<void**>(&acc));
    return own(acc);
}

std::wstring accessible_name(IAccessible* acc, VARIANT child) {
    BSTR raw = nullptr;
    acc->get_accName(child, &raw);
    std::wstring name = raw ? raw : L"";
    SysFreeString(raw);
    return name;
}

bool has_state(IAccessible* acc, VARIANT child, LONG state) {
    Variant result;
    return SUCCEEDED(acc->get_accState(child, &result.value))
        && result.value.vt == VT_I4 && (result.value.lVal & state) != 0;
}

bool button_bounds(LONG width, LONG height) {
    return width >= 16 && width <= 600 && height >= 16 && height <= 140;
}

void scan_msaa(IAccessible* acc, HWND bar, HWND list, int depth,
    std::vector<Button>& ordinary, std::vector<Button>& expanded) {
    LONG count = 0, obtained = 0;
    if (depth > 3 || FAILED(acc->get_accChildCount(&count)) || count <= 0 || count > 200) return;
    VARIANT children[200]{};
    if (FAILED(AccessibleChildren(acc, 0, count, children, &obtained))) {
        for (LONG i = 0; i < count; ++i) VariantClear(&children[i]);
        return;
    }
    std::vector<Button> group;
    std::wstring suffix;
    int remaining = 0;
    for (LONG i = 0; i < obtained; ++i) {
        Variant current;
        current.value = children[i];
        auto child = current.value;
        IAccessible* nested = nullptr;
        if (child.vt == VT_DISPATCH && child.pdispVal) {
            const GUID iid = {0x618736e0,0x3c3d,0x11cf,{0x81,0x0c,0x00,0xaa,0x00,0x38,0x9b,0x71}};
            child.pdispVal->QueryInterface(iid, reinterpret_cast<void**>(&nested));
        }
        auto owned_child = own(nested);
        if (!nested && child.vt != VT_I4) continue;
        auto current_acc = nested ? nested : acc;
        auto id = nested ? child_id(CHILDID_SELF) : child;
        Variant role;
        if (FAILED(current_acc->get_accRole(id, &role.value)) || role.value.vt != VT_I4) continue;
        LONG type = role.value.lVal;
        if (type == ROLE_SYSTEM_TOOLBAR || type == ROLE_SYSTEM_PANE || type == ROLE_SYSTEM_LIST ||
            type == ROLE_SYSTEM_CLIENT || type == ROLE_SYSTEM_GROUPING || type == ROLE_SYSTEM_WINDOW) {
            if (nested) scan_msaa(nested, bar, list, depth + 1, ordinary, expanded);
            continue;
        }
        auto name = accessible_name(current_acc, id);
        LONG x, y, width, height;
        if (FAILED(current_acc->accLocation(&x, &y, &width, &height, id))) continue;
        bool visible = !trim(name).empty() && button_bounds(width, height);
        RECT box{x, y, x + width, y + height};
        if (visible) ordinary.push_back({box, bar, name});
        if (depth != 0) continue;
        if (remaining && type == ROLE_SYSTEM_PUSHBUTTON && !nested && ends_with(name, suffix)) {
            if (visible) group.push_back({box, bar, name, list, child.lVal});
            if (!--remaining) expanded.insert(expanded.end(), group.begin(), group.end());
        } else {
            remaining = 0;
            if (type != ROLE_SYSTEM_PUSHBUTTON || nested || width || height) continue;
            auto parsed = group_suffix(name);
            // The classic task list places a hidden group header before its uncombined children.
            if (parsed.separated && parsed.count > 1 && generic(std::wstring_view(name).substr(0, parsed.offset))
                && has_state(acc, child, STATE_SYSTEM_INVISIBLE)) {
                remaining = parsed.count;
                suffix = name.substr(parsed.offset);
                group.clear();
            }
        }
    }
}

ComPtr<IUIAutomation> automation_client() {
    const GUID clsid = {0xff48dba4,0x60ef,0x4201,{0xaa,0x87,0x54,0x10,0x3e,0xef,0x59,0x4e}};
    const GUID iid = {0x30cbe57d,0xd9d0,0x452a,{0xab,0x13,0x7a,0xc5,0xac,0x48,0x25,0xee}};
    IUIAutomation* automation = nullptr;
    CoCreateInstance(clsid, nullptr, CLSCTX_INPROC_SERVER, iid, reinterpret_cast<void**>(&automation));
    return own(automation);
}

bool is_system_uia_button(IUIAutomationElement* item) {
    BSTR raw_id = nullptr;
    if (FAILED(item->get_CurrentAutomationId(&raw_id)) || !raw_id) return false;
    std::wstring automation_id = raw_id;
    SysFreeString(raw_id);
    for (auto ignored : {L"StartButton", L"SearchButton", L"TaskViewButton", L"WidgetsButton", L"ShowDesktopButton"}) {
        if (equal(automation_id, ignored)) return true;
    }
    return false;
}

void scan_uia(IUIAutomation* automation, HWND bar, HWND target, std::vector<Button>& found) {
    if (!automation) return;
    IUIAutomationCondition* choices[4]{};
    int count = 0;
    for (int type : {UIA_ButtonControlTypeId, UIA_ListItemControlTypeId, UIA_MenuItemControlTypeId, UIA_SplitButtonControlTypeId}) {
        VARIANT value = child_id(type);
        if (SUCCEEDED(automation->CreatePropertyCondition(UIA_ControlTypePropertyId, value, &choices[count]))) ++count;
    }
    IUIAutomationCondition* raw_condition = nullptr;
    if (count) automation->CreateOrConditionFromNativeArray(choices, count, &raw_condition);
    for (int i = 0; i < count; ++i) choices[i]->Release();
    auto condition = own(raw_condition);
    IUIAutomationElement* raw_root = nullptr;
    if (!condition || FAILED(automation->ElementFromHandle(target, &raw_root))) return;
    auto root = own(raw_root);
    IUIAutomationElementArray* raw_items = nullptr;
    if (FAILED(root->FindAll(TreeScope_Descendants, condition.get(), &raw_items))) return;
    auto items = own(raw_items);
    int length = 0;
    items->get_Length(&length);
    for (int i = 0; i < length; ++i) {
        IUIAutomationElement* raw_item = nullptr;
        if (FAILED(items->GetElement(i, &raw_item))) continue;
        auto item = own(raw_item);
        if (is_system_uia_button(item.get())) continue;
        RECT bounds{};
        if (FAILED(item->get_CurrentBoundingRectangle(&bounds)) ||
            !button_bounds(bounds.right - bounds.left, bounds.bottom - bounds.top)) continue;
        BSTR raw_name = nullptr;
        item->get_CurrentName(&raw_name);
        std::wstring name = raw_name ? raw_name : L"";
        SysFreeString(raw_name);
        if (trim(name).empty()) continue;
        auto duplicate = std::any_of(found.begin(), found.end(), [&](const Button& button) {
            return EqualRect(&button.rect, &bounds) && equal(button.name, name);
        });
        if (!duplicate) found.push_back({bounds, bar, std::move(name)});
    }
}

void scan() {
    std::vector<HWND> bars;
    std::vector<TargetWindow> targets;
    std::vector<RECT> rects;
    std::vector<Button> ordinary, expanded;
    EnumWindows(collect_bar, reinterpret_cast<LPARAM>(&bars));
    EnumWindows(collect_target, reinterpret_cast<LPARAM>(&targets));
    auto automation = targets.empty() ? own<IUIAutomation>(nullptr) : automation_client();
    for (HWND bar : bars) {
        RECT bounds{};
        if (GetWindowRect(bar, &bounds)) rects.push_back(bounds);
        if (targets.empty()) continue;
        HWND list = find_task_list(bar);
        auto client = list ? accessible_client(list) : own<IAccessible>(nullptr);
        if (client) scan_msaa(client.get(), bar, list, 0, ordinary, expanded);
        scan_uia(automation.get(), bar, list ? list : bar, ordinary);
    }
    for (auto& item : ordinary) {
        match_target(item, targets);
        if (item.target || !item.skip.empty()) expanded.push_back(std::move(item));
    }
    std::lock_guard lock(cache_lock);
    taskbar_rects = std::move(rects);
    rects_updated = GetTickCount();
    buttons = std::move(expanded);
}

bool hits_child(IAccessible* acc, POINT point, LONG child) {
    Variant result;
    return SUCCEEDED(acc->accHitTest(point.x, point.y, &result.value))
        && result.value.vt == VT_I4 && result.value.lVal == child;
}

bool modified_click() {
    for (int key : {VK_LBUTTON, VK_RBUTTON, VK_SHIFT, VK_MENU, VK_LWIN, VK_RWIN})
        if (GetAsyncKeyState(key) < 0) return true;
    return false;
}

void close_or_kill_target(HWND hwnd, DWORD expected_pid, const std::wstring& expected_title, bool folder, bool force_kill) {
    if (!hwnd || !IsWindow(hwnd) || !IsWindowVisible(hwnd)) return;
    auto title = window_title(hwnd);
    if (title.empty()) return;
    if (folder) {
        if (title == expected_title && is_folder(hwnd) && PostMessageW(hwnd, WM_CLOSE, 0, 0))
            report_status(L"已通过任务栏中键关闭文件夹：" + expected_title, true);
        return;
    }
    if (is_folder(hwnd) || is_shell_window(hwnd)) return;
    if (!force_kill) {
        if (PostMessageW(hwnd, WM_CLOSE, 0, 0)) {
            report_status(L"已通过任务栏中键关闭窗口：" + title, true);
        } else {
            DWORD err = GetLastError();
            report_status(err == ERROR_ACCESS_DENIED
                ? L"权限不足，无法关闭目标窗口，请以管理员身份运行本工具。"
                : L"无法关闭窗口：" + title, false);
        }
        return;
    }
    DWORD window_pid = 0;
    GetWindowThreadProcessId(hwnd, &window_pid);
    if (!window_pid || window_pid == GetCurrentProcessId()) return;
    DWORD target_pid = window_pid;
    auto exe = process_exe_name(window_pid);
    if (equal(exe, L"ApplicationFrameHost.exe") || class_is(hwnd, L"ApplicationFrameWindow")) {
        DWORD child_pid = 0;
        std::wstring child_exe;
        if (!resolve_uwp_child_pid(hwnd, window_pid, child_pid, child_exe)) return;
        target_pid = child_pid;
        exe = std::move(child_exe);
    }
    if ((expected_pid && target_pid != expected_pid) || exe.empty() || is_protected_process(exe)) return;

    auto all = main_support::snapshot();
    auto proc = main_support::inspect(target_pid, hwnd, all);
    auto plan = main_support::plan_kill(proc, main_support::KillMode::selected, true, all);
    std::wstring error;
    unsigned killed = main_support::execute_kill(plan, error);
    if (killed > 0) {
        std::wstring msg = L"已通过 Ctrl+任务栏中键强杀程序：" + proc.name;
        if (killed == 1) msg += L" (PID: " + std::to_wstring(proc.id) + L")";
        else msg += L"（共结束 " + std::to_wstring(killed) + L" 个进程）";
        report_status(msg, true);
    } else {
        report_status(error.empty() ? L"无法强杀程序：" + expected_title : error, false);
    }
}

void close_expanded(const Click& click) {
    const auto& button = click.button;
    if (WindowFromPoint(click.point) != button.classic_list) return;
    auto acc = accessible_client(button.classic_list);
    if (!acc) return;
    std::vector<Button> ordinary, live;
    scan_msaa(acc.get(), button.bar, button.classic_list, 0, ordinary, live);
    auto same_button = std::find_if(live.begin(), live.end(), [&](const Button& item) {
        return item.child == button.child && item.name == button.name && PtInRect(&item.rect, click.point);
    });
    if (same_button == live.end() || !hits_child(acc.get(), click.point, button.child) || !enabled) return;

    HWND previous = GetForegroundWindow();
    auto id = child_id(button.child);
    bool active = has_state(acc.get(), id, STATE_SYSTEM_PRESSED);
    if (!active) {
        POINT cursor{};
        if (!GetCursorPos(&cursor) || !PtInRect(&button.rect, cursor) || WindowFromPoint(cursor) != button.classic_list
            || !hits_child(acc.get(), cursor, button.child) || modified_click() || !enabled) return;
        // Shell needs an input event to activate an inactive Explorer button.
        INPUT input[2]{};
        input[0].type = input[1].type = INPUT_MOUSE;
        input[0].mi.dwFlags = MOUSEEVENTF_LEFTDOWN;
        input[1].mi.dwFlags = MOUSEEVENTF_LEFTUP;
        if (SendInput(2, input, sizeof(INPUT)) != 2) return;
    }
    for (int i = 0; i < 12 && enabled; ++i) {
        HWND current = GetForegroundWindow();
        if (current && (active ? current == previous : current != previous) && has_state(acc.get(), id, STATE_SYSTEM_PRESSED)) {
            auto title = IsWindowVisible(current) ? window_title(current) : std::wstring{};
            if (!title.empty() && hits_child(acc.get(), click.point, button.child)
                && accessible_name(acc.get(), id) == button.name && has_state(acc.get(), id, STATE_SYSTEM_PRESSED)
                && GetForegroundWindow() == current && enabled) {
                close_or_kill_target(current, 0, title, is_folder(current), click.force_kill);
            }
            return;
        }
        Sleep(15);
    }
}

bool inside_taskbar(POINT point) {
    std::lock_guard lock(cache_lock);
    if (taskbar_rects.empty() || GetTickCount() - rects_updated > 3000) {
        std::vector<HWND> bars;
        EnumWindows(collect_bar, reinterpret_cast<LPARAM>(&bars));
        taskbar_rects.clear();
        for (HWND bar : bars) {
            RECT rect{};
            if (GetWindowRect(bar, &rect)) taskbar_rects.push_back(rect);
        }
        rects_updated = GetTickCount();
    }
    return std::any_of(taskbar_rects.begin(), taskbar_rects.end(), [&](const RECT& rect) { return PtInRect(&rect, point); });
}

LRESULT CALLBACK on_mouse(int code, WPARAM message, LPARAM data) {
    if (code >= 0 && enabled) {
        POINT point = reinterpret_cast<MSLLHOOKSTRUCT*>(data)->pt;
        if (message == WM_MOUSEMOVE) {
            bool inside = inside_taskbar(point);
            if (inside && (!pointer_inside || GetTickCount() - last_signal >= 180)) {
                last_signal = GetTickCount();
                SetEvent(scan_event);
            }
            pointer_inside = inside;
        } else if (message == WM_MBUTTONDOWN && inside_taskbar(point)) {
            HWND hit = WindowFromPoint(point);
            std::lock_guard lock(cache_lock);
            for (auto it = buttons.begin(); it != buttons.end(); ++it) {
                if (!PtInRect(&it->rect, point)) continue;
                if (it->classic_list) {
                    if (hit != it->classic_list || modified_click()) continue;
                    down_ctrl = GetAsyncKeyState(VK_CONTROL) < 0;
                    button_down = *it;
                    swallow_up = true;
                    return 1;
                }
                if (GetAncestor(hit, GA_ROOT) != it->bar) continue;
                if (it->target && !modified_click()) {
                    down_ctrl = GetAsyncKeyState(VK_CONTROL) < 0;
                    button_down = *it;
                    swallow_up = true;
                    return 1;
                }
                if (!it->skip.empty()) report_status(it->skip, false);
                break;
            }
            SetEvent(scan_event);
        } else if (message == WM_MBUTTONUP && swallow_up) {
            bool ctrl = down_ctrl;
            swallow_up = false;
            down_ctrl = false;
            if (button_down && PtInRect(&button_down->rect, point)) {
                std::lock_guard lock(cache_lock);
                pending = Click{std::move(*button_down), point, ctrl};
                SetEvent(scan_event);
            }
            button_down.reset();
            return 1;
        }
    }
    return CallNextHookEx(nullptr, code, message, data);
}

void CALLBACK on_window_change(HWINEVENTHOOK, DWORD event, HWND window, LONG object, LONG child, DWORD, DWORD) {
    if (enabled && window && object == OBJID_WINDOW && child == CHILDID_SELF && GetAncestor(window, GA_ROOT) == window
        && (event != EVENT_OBJECT_NAMECHANGE || (IsWindowVisible(window) && !GetWindow(window, GW_OWNER)))) SetEvent(scan_event);
}

DWORD WINAPI work(void*) {
    if (FAILED(CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED))) return 1;
    HANDLE signals[]{stop_event, scan_event};
    bool scanned = false;
    for (;;) {
        DWORD signal = WaitForMultipleObjects(2, signals, FALSE, scanned || pointer_inside ? 1500 : INFINITE);
        if (signal == WAIT_OBJECT_0 || signal == WAIT_FAILED) break;
        if (!enabled || (signal == WAIT_TIMEOUT && !pointer_inside)) {
            if (scanned) {
                scanned = false;
                EmptyWorkingSet(GetCurrentProcess());
            }
            continue;
        }
        std::optional<Click> click;
        {
            std::lock_guard lock(cache_lock);
            click.swap(pending);
        }
        if (click) {
            if (click->button.classic_list) close_expanded(*click);
            else close_or_kill_target(click->button.target, click->button.pid, click->button.title, click->button.is_folder, click->force_kill);
        }
        scan();
        scanned = true;
    }
    CoUninitialize();
    return 0;
}
}

namespace taskbar {
void start(HINSTANCE instance, Report report) {
    report_status = report;
    if (!worker) {
        if (!stop_event) stop_event = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        if (!scan_event) scan_event = CreateEventW(nullptr, FALSE, FALSE, nullptr);
        if (!stop_event || !scan_event) return;
        worker = CreateThread(nullptr, 0, work, nullptr, 0, nullptr);
        if (!worker) return;
    }
    enabled = true;
    if (!mouse_hook) mouse_hook = SetWindowsHookExW(WH_MOUSE_LL, on_mouse, instance, 0);
    if (!visibility_hook)
        visibility_hook = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_HIDE, nullptr, on_window_change, 0, 0, WINEVENT_SKIPOWNPROCESS);
    if (!name_hook)
        name_hook = SetWinEventHook(EVENT_OBJECT_NAMECHANGE, EVENT_OBJECT_NAMECHANGE, nullptr, on_window_change, 0, 0, WINEVENT_SKIPOWNPROCESS);
    refresh();
}

void refresh() {
    if (enabled) SetEvent(scan_event);
}

void pause() {
    enabled = false;
    pointer_inside = false;
    if (mouse_hook) UnhookWindowsHookEx(mouse_hook);
    if (visibility_hook) UnhookWinEvent(visibility_hook);
    if (name_hook) UnhookWinEvent(name_hook);
    mouse_hook = nullptr;
    visibility_hook = name_hook = nullptr;
    button_down.reset();
    swallow_up = false;
    down_ctrl = false;
    std::lock_guard lock(cache_lock);
    pending.reset();
}

void stop() {
    pause();
    if (worker) {
        SetEvent(stop_event);
        if (WaitForSingleObject(worker, 1000) != WAIT_OBJECT_0) ExitProcess(0);
        CloseHandle(worker);
    }
    if (stop_event) CloseHandle(stop_event);
    if (scan_event) CloseHandle(scan_event);
}

bool self_test() {
    std::vector<TargetWindow> targets{
        {reinterpret_cast<HWND>(1), 100, L"C:\\测试\\文件", L"explorer.exe", true},
        {reinterpret_cast<HWND>(2), 100, L"文件资源管理器", L"explorer.exe", true},
        {reinterpret_cast<HWND>(3), 200, L"无标题 - 记事本", L"notepad.exe", false},
        {reinterpret_cast<HWND>(4), 300, L"main.cpp - Visual Studio Code", L"Code.exe", false},
        {reinterpret_cast<HWND>(5), 400, L"Tab1 - Google Chrome", L"chrome.exe", false},
        {reinterpret_cast<HWND>(6), 400, L"Tab2 - Google Chrome", L"chrome.exe", false}
    };
    Button named{{}, nullptr, L"文件 - 1 个运行窗口"};
    Button grouped{{}, nullptr, L"文件资源管理器 - 2 个运行窗口"};
    Button generic_button{{}, nullptr, L"文件资源管理器 - 1 个运行窗口"};
    Button notepad_exact{{}, nullptr, L"无标题 - 记事本 - 1 个运行窗口"};
    Button vscode_combined{{}, nullptr, L"Visual Studio Code"};
    Button chrome_grouped{{}, nullptr, L"Google Chrome - 2 个运行窗口"};
    Button chrome_ambiguous{{}, nullptr, L"Google Chrome"};
    Button start_btn{{}, nullptr, L"开始"};
    match_target(named, targets);
    match_target(grouped, targets);
    match_target(generic_button, targets);
    match_target(notepad_exact, targets);
    match_target(vscode_combined, targets);
    match_target(chrome_grouped, targets);
    match_target(chrome_ambiguous, targets);
    match_target(start_btn, targets);
    return named.target == targets[0].window && named.is_folder
        && !grouped.target && !grouped.skip.empty()
        && !generic_button.target && !generic_button.skip.empty()
        && notepad_exact.target == targets[2].window && !notepad_exact.is_folder && notepad_exact.pid == 200
        && vscode_combined.target == targets[3].window && !vscode_combined.is_folder && vscode_combined.pid == 300
        && !chrome_grouped.target && !chrome_grouped.skip.empty()
        && !chrome_ambiguous.target && !chrome_ambiguous.skip.empty()
        && !start_btn.target && start_btn.skip.empty()
        && is_protected_process(L"explorer.exe") && is_protected_process(L"ApplicationFrameHost.exe")
        && !is_protected_process(L"notepad.exe")
        && group_suffix(L"File Explorer — 12 running windows").count == 12;
}

bool probe() {
    if (FAILED(CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED))) return false;
    std::vector<HWND> bars;
    std::vector<TargetWindow> targets;
    EnumWindows(collect_bar, reinterpret_cast<LPARAM>(&bars));
    EnumWindows(collect_target, reinterpret_cast<LPARAM>(&targets));
    std::wstring output = L"OpenTargets=" + std::to_wstring(targets.size()) + L"\r\n";
    for (const auto& item : targets) {
        output += (item.is_folder ? L"  Folder " : L"  App [" + item.exe_name + L" PID=" + std::to_wstring(item.pid) + L"] ")
            + item.title + L"\r\n";
    }
    output += L"Taskbars=" + std::to_wstring(bars.size()) + L"\r\n";
    {
        auto automation = automation_client();
        for (HWND bar : bars) {
            HWND list = find_task_list(bar);
            std::vector<Button> ordinary, expanded;
            auto client = list ? accessible_client(list) : own<IAccessible>(nullptr);
            if (client) scan_msaa(client.get(), bar, list, 0, ordinary, expanded);
            scan_uia(automation.get(), bar, list ? list : bar, ordinary);
            output += L"  Taskbar buttons=" + std::to_wstring(ordinary.size()) + L"\r\n";
            for (auto& button : ordinary) {
                auto independent = std::any_of(expanded.begin(), expanded.end(), [&](const Button& item) {
                    POINT center{(button.rect.left + button.rect.right)/2, (button.rect.top + button.rect.bottom)/2};
                    return equal(item.name, button.name) && PtInRect(&item.rect, center);
                });
                match_target(button, targets);
                output += L"    " + button.name + (independent ? L" => INDIVIDUAL EXPLORER BUTTON"
                    : button.target ? (button.is_folder ? L" => MATCH FOLDER " : L" => MATCH APP [" + button.exe_name + L"] ") + button.title
                    : button.skip.empty() ? L" => IGNORE" : L" => SKIP " + button.skip)
                    + L"\r\n";
            }
        }
    }
    CoUninitialize();
    int length = WideCharToMultiByte(CP_UTF8, 0, output.data(), static_cast<int>(output.size()), nullptr, 0, nullptr, nullptr);
    std::string bytes(length, '\0');
    if (length) WideCharToMultiByte(CP_UTF8, 0, output.data(), static_cast<int>(output.size()), bytes.data(), length, nullptr, nullptr);
    DWORD written = 0;
    return WriteFile(GetStdHandle(STD_OUTPUT_HANDLE), bytes.data(), length, &written, nullptr) && written == static_cast<DWORD>(length);
}
}
