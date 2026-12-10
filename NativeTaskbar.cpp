#include "NativeTaskbar.h"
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

struct Folder {
    HWND window;
    std::wstring title;
};

struct Button {
    RECT rect;
    HWND bar;
    std::wstring name;
    HWND classic_list = nullptr;
    LONG child = 0;
    HWND folder = nullptr;
    std::wstring title;
    std::wstring skip;
};

struct Click {
    Button button;
    POINT point;
};

std::mutex cache_lock;
std::vector<RECT> taskbar_rects;
std::vector<Button> buttons;
std::optional<Click> pending;
std::optional<Button> button_down;
std::atomic<bool> enabled{false};
std::atomic<bool> pointer_inside{false};
DWORD rects_updated, last_signal;
bool swallow_up;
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

void match_folder(Button& button, const std::vector<Folder>& folders) {
    auto raw = visible_text(button.name);
    auto suffix = group_suffix(raw);
    if (suffix.count > 1) {
        if (generic(trim(std::wstring_view(raw).substr(0, suffix.offset))))
            button.skip = L"按钮 [" + raw + L"] 为合并分组，按规则跳过";
        return;
    }
    auto label = normalize(raw);
    if (label.empty()) return;

    auto label_leaf = leaf(label);
    const Folder* target = nullptr;
    size_t matches = 0;
    bool is_generic = generic(label);
    for (const auto& folder : folders) {
        auto name = normalize(folder.title);
        auto name_leaf = leaf(name);
        if (is_generic ? folders.size() == 1 || generic(name)
            : equal(raw, visible_text(folder.title)) || equal(name, label)
              || (!label_leaf.empty() && equal(name, label_leaf))
              || (!name_leaf.empty() && equal(name_leaf, label))) {
            target = &folder;
            ++matches;
        }
    }
    if (matches == 1 && (!is_generic || folders.size() == 1 || suffix.count != 1)) {
        button.folder = target->window;
        button.title = target->title;
    } else if (matches > 1) {
        button.skip = L"存在 " + std::to_wstring(matches) + L" 个同名文件夹 [" + label + L"]，按规则跳过";
    } else if (is_generic && folders.size() > 1) {
        button.skip = L"按钮 [" + label + L"] 为通用分组图标（当前打开 "
            + std::to_wstring(folders.size()) + L" 个文件夹），按规则跳过";
    }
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

BOOL CALLBACK collect_bar(HWND window, LPARAM context) {
    if (IsWindowVisible(window) && (class_is(window, L"Shell_TrayWnd") || class_is(window, L"Shell_SecondaryTrayWnd")))
        reinterpret_cast<std::vector<HWND>*>(context)->push_back(window);
    return TRUE;
}

BOOL CALLBACK collect_folder(HWND window, LPARAM context) {
    if (IsWindowVisible(window) && is_folder(window)) {
        auto title = window_title(window);
        if (!title.empty()) reinterpret_cast<std::vector<Folder>*>(context)->push_back({window, std::move(title)});
    }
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
    std::vector<Folder> folders;
    std::vector<RECT> rects;
    std::vector<Button> ordinary, expanded;
    EnumWindows(collect_bar, reinterpret_cast<LPARAM>(&bars));
    EnumWindows(collect_folder, reinterpret_cast<LPARAM>(&folders));
    auto automation = folders.empty() ? own<IUIAutomation>(nullptr) : automation_client();
    for (HWND bar : bars) {
        RECT bounds{};
        if (GetWindowRect(bar, &bounds)) rects.push_back(bounds);
        if (folders.empty()) continue;
        HWND list = find_task_list(bar);
        auto client = list ? accessible_client(list) : own<IAccessible>(nullptr);
        if (client) scan_msaa(client.get(), bar, list, 0, ordinary, expanded);
        scan_uia(automation.get(), bar, list ? list : bar, ordinary);
    }
    for (auto& item : ordinary) {
        match_folder(item, folders);
        if (item.folder || !item.skip.empty()) expanded.push_back(std::move(item));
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
    for (int key : {VK_LBUTTON, VK_RBUTTON, VK_SHIFT, VK_CONTROL, VK_MENU, VK_LWIN, VK_RWIN})
        if (GetAsyncKeyState(key) < 0) return true;
    return false;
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
            auto title = IsWindowVisible(current) && is_folder(current) ? window_title(current) : std::wstring{};
            if (!title.empty() && hits_child(acc.get(), click.point, button.child)
                && accessible_name(acc.get(), id) == button.name && has_state(acc.get(), id, STATE_SYSTEM_PRESSED)
                && GetForegroundWindow() == current && enabled && PostMessageW(current, WM_CLOSE, 0, 0)) {
                report_status(title, true);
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
                    button_down = *it;
                    swallow_up = true;
                    return 1;
                }
                if (GetAncestor(hit, GA_ROOT) != it->bar) continue;
                if (it->folder && is_folder(it->folder) && window_title(it->folder) == it->title
                    && PostMessageW(it->folder, WM_CLOSE, 0, 0)) {
                    report_status(it->title, true);
                    buttons.erase(it);
                    swallow_up = true;
                    SetEvent(scan_event);
                    return 1;
                }
                if (!it->skip.empty()) report_status(it->skip, false);
                break;
            }
            SetEvent(scan_event);
        } else if (message == WM_MBUTTONUP && swallow_up) {
            swallow_up = false;
            if (button_down && PtInRect(&button_down->rect, point)) {
                std::lock_guard lock(cache_lock);
                pending = Click{std::move(*button_down), point};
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
        && (event != EVENT_OBJECT_NAMECHANGE || is_folder(window))) SetEvent(scan_event);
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
        if (click) close_expanded(*click);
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
    std::vector<Folder> folders{{reinterpret_cast<HWND>(1), L"C:\\测试\\文件"}, {reinterpret_cast<HWND>(2), L"文件资源管理器"}};
    Button named{{}, nullptr, L"文件 - 1 个运行窗口"};
    Button grouped{{}, nullptr, L"文件资源管理器 - 2 个运行窗口"};
    Button generic_button{{}, nullptr, L"文件资源管理器 - 1 个运行窗口"};
    match_folder(named, folders);
    match_folder(grouped, folders);
    match_folder(generic_button, folders);
    return named.folder == folders[0].window && !grouped.folder && !grouped.skip.empty()
        && !generic_button.folder && !generic_button.skip.empty()
        && group_suffix(L"File Explorer — 12 running windows").count == 12;
}

bool probe() {
    if (FAILED(CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED))) return false;
    std::vector<HWND> bars;
    std::vector<Folder> folders;
    EnumWindows(collect_bar, reinterpret_cast<LPARAM>(&bars));
    EnumWindows(collect_folder, reinterpret_cast<LPARAM>(&folders));
    std::wstring output = L"OpenFolders=" + std::to_wstring(folders.size()) + L"\r\n";
    for (const auto& folder : folders) output += L"  Folder " + folder.title + L"\r\n";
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
                match_folder(button, folders);
                output += L"    " + button.name + (independent ? L" => INDIVIDUAL EXPLORER BUTTON"
                    : button.folder ? L" => MATCH " + button.title : button.skip.empty() ? L" => IGNORE" : L" => SKIP " + button.skip)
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
