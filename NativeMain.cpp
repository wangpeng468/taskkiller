#include "NativeMainSupport.h"
#include "NativeTaskbar.h"
#include <commctrl.h>
#include <dwmapi.h>
#include <psapi.h>
#include <shellapi.h>
#include <uxtheme.h>
#include <windowsx.h>
#include <algorithm>
#include <array>
#include <cstring>
#include <cwchar>
#include <mutex>
#include <utility>

namespace {
using namespace main_support;
constexpr wchar_t app_class[] = L"XTaskKiller.Main";
constexpr wchar_t overlay_class[] = L"XTaskKiller.Outline";
constexpr wchar_t ghost_class[] = L"XTaskKiller.Collapse";
constexpr UINT tray_message = WM_APP + 1, status_message = WM_APP + 2, pick_message = WM_APP + 3;
constexpr UINT pick_timer = 1, trim_timer = 2, animate_timer = 3;
constexpr int width_min = 568, height_main = 540, status_top = 515;

enum Id {
    drag = 100, elevate, status_line, hotkey_label, hotkey, topmost, theme,
    search_label, search_box, clear_search, refresh, matches,
    instances_label, instances, window_label, window_info, process_label, process_info,
    ancestry_label, ancestry_info, main_button, chain_button, folder_label, folder_info,
    path_label, path_info, tree, autostart, middle, open_folder, copy_folder, kill_one, kill_children, kill_name,
    compact_title, compact_process, open_running_folder, last_control,
    menu_show = 200, menu_pick, menu_topmost, menu_autostart, menu_middle, menu_theme, menu_exit,
    chain_first = 300
};

struct Palette {
    COLORREF canvas, card, input, border, text, muted, accent, primary, tint, danger, danger_tint;
};

struct Layout {
    RECT discovery{}, detail{}, actions{}, settings{};
    std::array<RECT, last_control - drag> fields{};
};

struct App {
    HINSTANCE module = nullptr;
    HWND window = nullptr, tip = nullptr, outline = nullptr, ghost = nullptr;
    HICON icon = nullptr;
    HFONT font = nullptr, emphasis = nullptr, heading = nullptr, title_font = nullptr, caption = nullptr;
    HBRUSH canvas_brush = nullptr, card_brush = nullptr, input_brush = nullptr, outline_brush = nullptr;
    HBITMAP frame = nullptr;
    SIZE frame_size{};
    std::array<HWND, last_control - drag> controls{};
    std::wstring executable, ini_path;
    Settings settings;
    Palette colors{};
    Layout layout;
    RECT normal{}, previous_outline{}, animation_from{}, animation_to{};
    ULONGLONG animation_started = 0;
    UINT taskbar_created = 0;
    int dpi = 96;
    int registered_hotkey = 0;
    bool elevated = false, typing = false, updating = false;
    bool picking = false, dragging = false, swallow_left = false, swallow_right = false;
    bool animating = false, exiting = false;
    HHOOK picker_hook = nullptr;
    std::vector<Process> processes;
    std::vector<Group> groups;
    std::vector<DWORD> instance_ids;
    std::vector<Target> chain;
    std::wstring locked, chain_tip;
    Target selected, candidate;
    std::mutex report_lock;
    std::wstring report;
    bool report_success = false;
    COLORREF status_color = 0;

    HWND c(Id id) const { return controls[id - drag]; }
    int px(int value) const { return MulDiv(value, dpi, 96); }
    void text(Id id, const std::wstring& value) const { SetWindowTextW(c(id), value.c_str()); }
    void set_status(const std::wstring& value, COLORREF color = 0) {
        status_color = color;
        text(status_line, value);
        RECT status{};
        GetClientRect(window, &status);
        status.top = px(status_top);
        InvalidateRect(window, &status, FALSE);
    }
};

class SingleInstance {
public:
    ~SingleInstance() {
        if (owner_) CloseHandle(owner_);
        if (startup_) CloseHandle(startup_);
    }
    bool begin(std::wstring executable) {
        CharLowerBuffW(executable.data(), static_cast<DWORD>(executable.size()));
        uint64_t hash = 14695981039346656037ull;
        for (wchar_t ch : executable) hash = (hash ^ ch) * 1099511628211ull;
        name_ = L"XTaskKiller.Instance." + std::to_wstring(hash);
        replacement_ = RegisterWindowMessageW(name_.c_str());
        if (!replacement_) return false;
        auto gate = L"Local\\" + name_ + L".Startup";
        startup_ = CreateMutexExW(nullptr, gate.c_str(), 0, SYNCHRONIZE);
        if (!startup_ || !lock_mutex(startup_)) return false;
        Replacement request{name_.c_str(), replacement_, nullptr};
        EnumWindows(request_replacement, reinterpret_cast<LPARAM>(&request));
        bool exited = !request.process || WaitForSingleObject(request.process, 6000) == WAIT_OBJECT_0;
        if (request.process) CloseHandle(request.process);
        return exited;
    }
    bool acquire() {
        auto owner = L"Local\\" + name_ + L".Owner";
        owner_ = CreateMutexExW(nullptr, owner.c_str(), 0, SYNCHRONIZE);
        return owner_ && lock_mutex(owner_);
    }
    bool ready(HWND window) {
        ChangeWindowMessageFilterEx(window, replacement_, MSGFLT_ALLOW, nullptr);
        if (!SetPropW(window, name_.c_str(), reinterpret_cast<HANDLE>(1))) return false;
        if (!ReleaseMutex(startup_)) return false;
        CloseHandle(startup_);
        startup_ = nullptr;
        return true;
    }
    bool replacement(UINT message) const { return replacement_ && message == replacement_; }

private:
    struct Replacement {
        const wchar_t* property;
        UINT message;
        HANDLE process;
    };
    static bool lock_mutex(HANDLE mutex) {
        DWORD result = WaitForSingleObject(mutex, 6000);
        return result == WAIT_OBJECT_0 || result == WAIT_ABANDONED;
    }
    static BOOL CALLBACK request_replacement(HWND window, LPARAM data) {
        auto& request = *reinterpret_cast<Replacement*>(data);
        if (!GetPropW(window, request.property)) return TRUE;
        DWORD pid = 0;
        GetWindowThreadProcessId(window, &pid);
        request.process = OpenProcess(SYNCHRONIZE, FALSE, pid);
        PostMessageW(window, request.message, 0, 0);
        return FALSE;
    }
    std::wstring name_;
    HANDLE startup_ = nullptr, owner_ = nullptr;
    UINT replacement_ = 0;
};

SingleInstance instance_guard;
App app;
LRESULT CALLBACK main_proc(HWND hwnd, UINT message, WPARAM wp, LPARAM lp);
void begin_picker(bool drag_mode);
void end_picker(bool choose);
void show_main();
void on_taskbar_status(const std::wstring& message, bool closed);

std::wstring control_text(HWND control) {
    int length = GetWindowTextLengthW(control);
    std::wstring text(length + 1, L'\0');
    int actual = GetWindowTextW(control, text.data(), length + 1);
    text.resize(actual);
    return text;
}

std::wstring pid_text(DWORD pid) { return L"PID: " + std::to_wstring(pid); }

std::wstring handle_text(HWND hwnd) {
    wchar_t result[32]{};
    swprintf(result, ARRAYSIZE(result), L"0x%llX", static_cast<unsigned long long>(reinterpret_cast<uintptr_t>(hwnd)));
    return result;
}

bool running_elevated() {
    HANDLE token = nullptr;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) return false;
    TOKEN_ELEVATION value{};
    DWORD returned = 0;
    BOOL ok = GetTokenInformation(token, TokenElevation, &value, sizeof(value), &returned);
    CloseHandle(token);
    return ok && value.TokenIsElevated != 0;
}

void notify(DWORD operation) {
    NOTIFYICONDATAW icon{};
    icon.cbSize = sizeof(icon);
    icon.hWnd = app.window;
    icon.uID = 1;
    icon.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
    icon.uCallbackMessage = tray_message;
    icon.hIcon = app.icon;
    auto tip = L"TaskKiller - 热键 " + hotkey_text(app.settings.modifiers, app.settings.key);
    lstrcpynW(icon.szTip, tip.c_str(), ARRAYSIZE(icon.szTip));
    Shell_NotifyIconW(operation, &icon);
}

bool register_hotkey(UINT mods, UINT key) {
    if (app.registered_hotkey && app.settings.modifiers == mods && app.settings.key == key) return true;
    int next = app.registered_hotkey == 0x5854 ? 0x5855 : 0x5854;
    if (!RegisterHotKey(app.window, next, mods | MOD_NOREPEAT, key)) return false;
    if (app.registered_hotkey) UnregisterHotKey(app.window, app.registered_hotkey);
    app.registered_hotkey = next;
    return true;
}

void release_runtime() {
    if (app.registered_hotkey) {
        UnregisterHotKey(app.window, app.registered_hotkey);
        app.registered_hotkey = 0;
    }
    notify(NIM_DELETE);
    taskbar::pause();
}

void acquire_runtime() {
    notify(NIM_ADD);
    if (!register_hotkey(app.settings.modifiers, app.settings.key)) app.set_status(L"拾取热键已被占用。",RGB(180,45,55));
    if (app.settings.middle) taskbar::start(app.module,on_taskbar_status);
}

void store_placement() {
    if (app.picking || app.animating || !IsWindowVisible(app.window) || IsIconic(app.window)) return;
    GetWindowRect(app.window, &app.normal);
    app.settings.placement = {app.normal.left, app.normal.top,
        app.normal.right - app.normal.left, app.normal.bottom - app.normal.top};
    app.settings.has_position = app.settings.has_size = true;
}

void persist() { save_settings(app.ini_path, app.settings); }

void apply_topmost() {
    SetWindowPos(app.window, app.settings.topmost || app.picking ? HWND_TOPMOST : HWND_NOTOPMOST,
        0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
}

void sync_checks() {
    SendMessageW(app.c(topmost), BM_SETCHECK, app.settings.topmost ? BST_CHECKED : BST_UNCHECKED, 0);
    SendMessageW(app.c(tree), BM_SETCHECK, app.settings.tree ? BST_CHECKED : BST_UNCHECKED, 0);
    SendMessageW(app.c(autostart), BM_SETCHECK, app.settings.autostart ? BST_CHECKED : BST_UNCHECKED, 0);
    SendMessageW(app.c(middle), BM_SETCHECK, app.settings.middle ? BST_CHECKED : BST_UNCHECKED, 0);
}

void button_states() {
    bool selected = app.selected.id && !app.locked.empty();
    EnableWindow(app.c(instances), !app.locked.empty());
    EnableWindow(app.c(open_folder), !app.selected.path.empty());
    EnableWindow(app.c(open_running_folder), !directory(app.selected.path).empty());
    EnableWindow(app.c(copy_folder), !app.selected.path.empty());
    EnableWindow(app.c(kill_one), selected);
    EnableWindow(app.c(kill_children), selected);
    EnableWindow(app.c(kill_name), selected);
    EnableWindow(app.c(main_button), app.chain.size() > 1);
    EnableWindow(app.c(chain_button), !app.chain.empty());
}

void update_details();

void clear_lock() {
    app.locked.clear();
    app.selected = {};
    app.instance_ids.clear();
    SendMessageW(app.c(instances), CB_RESETCONTENT, 0, 0);
    update_details();
}

void fill_suggestions() {
    app.groups = search(app.processes, control_text(app.c(search_box)));
    HWND list = app.c(matches);
    SendMessageW(list, WM_SETREDRAW, FALSE, 0);
    SendMessageW(list, LB_RESETCONTENT, 0, 0);
    for (const auto& group : app.groups) {
        auto line = group.name + L"    " + std::to_wstring(group.ids.size()) + L" 个实例";
        SendMessageW(list, LB_ADDSTRING, 0, reinterpret_cast<LPARAM>(line.c_str()));
    }
    if (!app.groups.empty()) SendMessageW(list, LB_SETCURSEL, 0, 0);
    SendMessageW(list, WM_SETREDRAW, TRUE, 0);
    InvalidateRect(list, nullptr, TRUE);
}

void update_details() {
    const auto& selected = app.selected;
    app.chain = ancestry(selected, app.processes);
    app.chain_tip.clear();
    if (!selected.id) {
        for (Id id : {window_info, process_info, ancestry_info, folder_info, path_info}) app.text(id, L"");
    } else {
        app.text(window_info, selected.window
            ? (selected.title.empty() ? L"（无标题）" : selected.title) + L"  [" + selected.window_class + L" | " + handle_text(selected.window) + L"]"
            : L"（无窗口）");
        app.text(process_info, selected.name + L"  (" + pid_text(selected.id) + L")");
        app.text(path_info, selected.path);
        app.text(folder_info, directory(selected.path));
        std::wstring main_text;
        if (!app.chain.empty()) {
            const auto& main = app.chain[main_process(app.chain)];
            main_text = main.name + L"  (" + pid_text(main.id) + L")";
            if (app.chain.size() >= 2) {
                const auto& launcher = app.chain[app.chain.size() - 2];
                main_text += L" · 启动自 " + launcher.name;
            }
            for (const auto& item : app.chain) {
                app.chain_tip += item.name + L" (" + pid_text(item.id) + L")";
                if (!item.path.empty()) app.chain_tip += L"  " + item.path;
                app.chain_tip += L"\r\n";
            }
        }
        app.text(ancestry_info, main_text);
    }
    button_states();
    InvalidateRect(app.window,&app.layout.detail,FALSE);
}

void lock_process(const std::wstring& name, DWORD preferred = 0, HWND pick = nullptr) {
    app.processes = snapshot();
    app.updating = true;
    app.locked = name;
    app.text(search_box, name);
    SendMessageW(app.c(search_box), EM_SETSEL, name.size(), name.size());
    app.updating = false;
    fill_suggestions();
    app.instance_ids.clear();
    SendMessageW(app.c(instances), CB_RESETCONTENT, 0, 0);
    int choice = 0;
    for (const auto& process : app.processes) {
        if (process.id == GetCurrentProcessId() || !equal(process.name, name)) continue;
        auto entry = inspect(process.id, nullptr, app.processes);
        std::wstring label = pid_text(process.id) + L"  |  "
            + (!entry.title.empty() ? entry.title : !entry.path.empty() ? directory(entry.path) : L"无窗口");
        SendMessageW(app.c(instances), CB_ADDSTRING, 0, reinterpret_cast<LPARAM>(label.c_str()));
        if (process.id == preferred) choice = static_cast<int>(app.instance_ids.size());
        app.instance_ids.push_back(process.id);
    }
    if (app.instance_ids.empty()) {
        clear_lock();
        app.set_status(L"此进程当前没有运行实例。");
        return;
    }
    HWND preferred_window = nullptr;
    if (pick) {
        DWORD pid = 0;
        GetWindowThreadProcessId(pick, &pid);
        if (pid == app.instance_ids[choice]) preferred_window = pick;
    }
    SendMessageW(app.c(instances), CB_SETCURSEL, choice, 0);
    app.selected = inspect(app.instance_ids[choice], preferred_window, app.processes);
    update_details();
    app.set_status(app.selected.path.empty() ? L"已锁定目标。当前权限无法读取程序路径。" : L"已锁定目标，可查看目录或结束进程。", app.colors.accent);
}

void commit_suggestion() {
    LRESULT index = SendMessageW(app.c(matches), LB_GETCURSEL, 0, 0);
    if (index >= 0 && static_cast<size_t>(index) < app.groups.size()) {
        auto name = app.groups[index].name;
        lock_process(name);
    }
}

void refresh_processes() {
    if (!app.locked.empty()) {
        auto name = app.locked;
        lock_process(name, app.selected.id);
    } else {
        app.processes = snapshot();
        fill_suggestions();
    }
}

void copy_path() {
    auto folder = directory(app.selected.path);
    if (folder.empty() || !OpenClipboard(app.window)) return;
    SIZE_T size = (folder.size() + 1) * sizeof(wchar_t);
    HGLOBAL value = GlobalAlloc(GMEM_MOVEABLE, size);
    if (value) {
        void* buffer = GlobalLock(value);
        if (buffer) {
            memcpy(buffer, folder.c_str(), size);
            GlobalUnlock(value);
            EmptyClipboard();
            if (SetClipboardData(CF_UNICODETEXT, value)) {
                value = nullptr;
                app.set_status(L"已复制运行目录。", app.colors.accent);
            }
        }
        if (value) GlobalFree(value);
    }
    CloseClipboard();
}

void reveal_path() {
    if (app.selected.path.empty()) return;
    std::wstring argument = L"/select,\"" + app.selected.path + L"\"";
    auto result = ShellExecuteW(app.window, L"open", L"explorer.exe", argument.c_str(), nullptr, SW_SHOWNORMAL);
    if (reinterpret_cast<intptr_t>(result) <= 32) app.set_status(L"无法打开运行目录。", RGB(180,45,55));
}

void open_running_directory() {
    auto folder = directory(app.selected.path);
    if (folder.empty()) return;
    auto result = ShellExecuteW(app.window, L"open", folder.c_str(), nullptr, nullptr, SW_SHOWNORMAL);
    if (reinterpret_cast<intptr_t>(result) <= 32) app.set_status(L"无法打开运行目录。", RGB(180,45,55));
}

void terminate_selection(KillMode mode) {
    if (app.locked.empty()) return;
    auto plan = plan_kill(app.selected, mode, app.settings.tree, snapshot());
    if (plan.empty()) {
        app.set_status(mode == KillMode::children ? L"没有可核验的子进程。" : L"无法核验目标进程，请刷新后重新选择。");
        return;
    }
    std::wstring action = mode == KillMode::children ? L"结束所有子进程" :
        mode == KillMode::same_name ? L"结束全部同名进程" : L"结束指定进程";
    auto description = app.selected.name + L"  (" + pid_text(app.selected.id) + L")\n\n"
        + action + L"，共 " + std::to_wstring(plan.size()) + L" 个进程。继续？";
    if (MessageBoxW(app.window, description.c_str(), action.c_str(),
        MB_YESNO | MB_ICONWARNING | MB_DEFBUTTON2) != IDYES) return;
    std::wstring error;
    unsigned count = execute_kill(plan, error);
    refresh_processes();
    app.set_status(L"已结束 " + std::to_wstring(count) + L" 个进程。" + (error.empty() ? L"" : L" " + error),
        error.empty() ? app.colors.accent : RGB(180,45,55));
}

void jump_to(const Target& item) {
    auto current = inspect(item.id, nullptr, snapshot());
    if (!current.id || !current.created || current.created != item.created) {
        app.set_status(L"该上级进程已退出或无法核验。");
        return;
    }
    lock_process(current.name, current.id);
}

void show_outline(const RECT& rect) {
    int width = rect.right - rect.left, height = rect.bottom - rect.top;
    if (width <= 0 || height <= 0) { ShowWindow(app.outline, SW_HIDE); return; }
    if (EqualRect(&rect, &app.previous_outline) && IsWindowVisible(app.outline)) return;
    int stroke = app.px(3);
    HRGN outside = CreateRectRgn(0, 0, width, height);
    HRGN inside = CreateRectRgn(stroke, stroke, std::max(stroke, width - stroke), std::max(stroke, height - stroke));
    if (outside && inside) CombineRgn(outside, outside, inside, RGN_DIFF);
    if (inside) DeleteObject(inside);
    if (outside && !SetWindowRgn(app.outline, outside, TRUE)) DeleteObject(outside);
    SetWindowPos(app.outline, HWND_TOPMOST, rect.left, rect.top, width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
    app.previous_outline = rect;
}

void poll_picker() {
    if (!app.picking) return;
    POINT point{};
    GetCursorPos(&point);
    HWND window = GetAncestor(WindowFromPoint(point), GA_ROOT);
    DWORD pid = 0;
    if (window) GetWindowThreadProcessId(window, &pid);
    if (!window || !pid || pid == GetCurrentProcessId()) {
        app.candidate = {};
        ShowWindow(app.outline, SW_HIDE);
        app.text(compact_title, L"移动鼠标到要拾取的窗口");
        app.text(compact_process, app.dragging ? L"松开鼠标锁定 · Esc 取消" : L"左键锁定 · 右键或 Esc 取消");
        return;
    }
    if (app.candidate.window != window || app.candidate.id != pid) {
        app.candidate = inspect(pid, window, app.processes);
        app.text(compact_title, (app.candidate.title.empty() ? L"（无标题）" : app.candidate.title)
            + L"  [" + app.candidate.window_class + L"]");
        app.text(compact_process, app.candidate.name + L"  " + pid_text(pid));
    } else {
        if (FAILED(DwmGetWindowAttribute(window, DWMWA_EXTENDED_FRAME_BOUNDS, &app.candidate.bounds, sizeof(RECT))))
            GetWindowRect(window, &app.candidate.bounds);
    }
    show_outline(app.candidate.bounds);
}

LRESULT CALLBACK picker_hook(int code, WPARAM message, LPARAM data) {
    if (code >= 0 && app.picking && !app.dragging) {
        if (message == WM_LBUTTONDOWN) { app.swallow_left = true; return 1; }
        if (message == WM_RBUTTONDOWN) { app.swallow_right = true; return 1; }
        if (message == WM_LBUTTONUP && app.swallow_left) {
            app.swallow_left = false;
            PostMessageW(app.window, pick_message, 1, 0);
            return 1;
        }
        if (message == WM_RBUTTONUP && app.swallow_right) {
            app.swallow_right = false;
            PostMessageW(app.window, pick_message, 0, 0);
            return 1;
        }
    }
    return CallNextHookEx(nullptr, code, message, data);
}

void close_animation() {
    app.animating = false;
    KillTimer(app.window, animate_timer);
    if (app.ghost) { DestroyWindow(app.ghost); app.ghost = nullptr; }
    if (app.frame) { DeleteObject(app.frame); app.frame = nullptr; }
}

void begin_picker(bool drag_mode) {
    if (app.picking) { end_picker(false); return; }
    if (app.animating) close_animation();
    if (!IsWindowVisible(app.window) || IsIconic(app.window)) show_main();
    store_placement();
    app.processes = snapshot();
    if (!drag_mode) {
        app.picker_hook = SetWindowsHookExW(WH_MOUSE_LL, picker_hook, app.module, 0);
        if (!app.picker_hook) { app.set_status(L"无法安装鼠标监听。"); return; }
    }
    app.picking = true;
    app.dragging = drag_mode;
    app.swallow_left = app.swallow_right = false;
    SetFocus(app.window);
    for (int id = drag; id < compact_title; ++id) ShowWindow(app.c(static_cast<Id>(id)), SW_HIDE);
    ShowWindow(app.c(open_running_folder), SW_HIDE);
    ShowWindow(app.c(compact_title), SW_SHOW);
    ShowWindow(app.c(compact_process), SW_SHOW);
    SetWindowPos(app.window, HWND_TOPMOST, app.normal.left, app.normal.top, app.px(448), app.px(111), 0);
    if (drag_mode) SetCapture(app.window);
    SetCursor(LoadCursorW(nullptr, IDC_CROSS));
    SetTimer(app.window, pick_timer, 35, nullptr);
    poll_picker();
}

void end_picker(bool choose) {
    if (!app.picking) return;
    if (choose) poll_picker();
    Target target = app.candidate;
    app.picking = app.dragging = false;
    KillTimer(app.window, pick_timer);
    if (GetCapture() == app.window) ReleaseCapture();
    if (app.picker_hook) { UnhookWindowsHookEx(app.picker_hook); app.picker_hook = nullptr; }
    app.candidate = {};
    ShowWindow(app.outline, SW_HIDE);
    ShowWindow(app.c(compact_title), SW_HIDE);
    ShowWindow(app.c(compact_process), SW_HIDE);
    SetWindowPos(app.window, app.settings.topmost ? HWND_TOPMOST : HWND_NOTOPMOST,
        app.normal.left, app.normal.top, app.normal.right - app.normal.left, app.normal.bottom - app.normal.top, 0);
    for (int id = drag; id < compact_title; ++id)
        if (id != elevate || !app.elevated) ShowWindow(app.c(static_cast<Id>(id)), SW_SHOW);
    ShowWindow(app.c(open_running_folder), SW_SHOW);
    SetCursor(LoadCursorW(nullptr, IDC_ARROW));
    if (choose && !target.name.empty()) lock_process(target.name, target.id, target.window);
    else app.set_status(L"已停止窗口拾取。");
}

LRESULT CALLBACK drag_subclass(HWND control, UINT message, WPARAM wp, LPARAM lp, UINT_PTR, DWORD_PTR) {
    if (message == WM_LBUTTONDOWN && !app.picking) { begin_picker(true); return 0; }
    return DefSubclassProc(control, message, wp, lp);
}

RECT box(int left, int top, int right, int bottom) {
    return {app.px(left), app.px(top), app.px(right), app.px(bottom)};
}

void rounded(HDC dc, RECT rect, int radius, COLORREF fill, COLORREF border) {
    if (IsRectEmpty(&rect)) return;
    auto brush = CreateSolidBrush(fill);
    auto pen = CreatePen(PS_SOLID, 1, border);
    auto old_brush = SelectObject(dc, brush);
    auto old_pen = SelectObject(dc, pen);
    RoundRect(dc, rect.left, rect.top, rect.right, rect.bottom, app.px(radius * 2), app.px(radius * 2));
    SelectObject(dc, old_pen);
    SelectObject(dc, old_brush);
    DeleteObject(pen);
    DeleteObject(brush);
}

void text_at(HDC dc, std::wstring_view value, RECT rect, HFONT font, COLORREF color, UINT align = DT_LEFT) {
    SetBkMode(dc, TRANSPARENT);
    SetTextColor(dc, color);
    auto previous = SelectObject(dc, font);
    DrawTextW(dc, value.data(), static_cast<int>(value.size()), &rect,
        align | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS | DT_NOPREFIX);
    SelectObject(dc, previous);
}

enum class Glyph { reticle, search, close, refresh };

void glyph_at(HDC dc, Glyph glyph, int x, int y, COLORREF color) {
    auto pen = CreatePen(PS_SOLID, std::max(1, app.px(1)), color);
    auto old_pen = SelectObject(dc, pen);
    auto old_brush = SelectObject(dc, GetStockObject(NULL_BRUSH));
    auto line = [&](int a, int b, int c, int d) {
        MoveToEx(dc, x + app.px(a), y + app.px(b), nullptr);
        LineTo(dc, x + app.px(c), y + app.px(d));
    };
    switch (glyph) {
    case Glyph::reticle:
        Ellipse(dc, x+app.px(3), y+app.px(3), x+app.px(13), y+app.px(13));
        line(8,0,8,5); line(8,11,8,16); line(0,8,5,8); line(11,8,16,8);
        break;
    case Glyph::search:
        Ellipse(dc, x+app.px(1), y+app.px(1), x+app.px(11), y+app.px(11));
        line(9,9,14,14);
        break;
    case Glyph::close:
        line(4,4,12,12); line(12,4,4,12);
        break;
    case Glyph::refresh:
        Arc(dc, x+app.px(2), y+app.px(2), x+app.px(14), y+app.px(14),
            x+app.px(10), y+app.px(2), x+app.px(14), y+app.px(7));
        line(10,9,13,6); line(13,6,16,9);
        break;
    }
    SelectObject(dc, old_brush);
    SelectObject(dc, old_pen);
    DeleteObject(pen);
}

void draw_control(const DRAWITEMSTRUCT& item) {
    HDC dc = item.hDC;
    auto id = static_cast<Id>(item.CtlID);
    bool down = (item.itemState & ODS_SELECTED) != 0;
    bool focus = (item.itemState & ODS_FOCUS) != 0;
    bool disabled = (item.itemState & (ODS_DISABLED | ODS_GRAYED)) != 0;
    bool active = !disabled && (down || GetPropW(item.hwndItem, L"TaskKiller.Hot"));
    bool danger = id == kill_one || id == kill_children || id == kill_name;
    HBRUSH behind = id == drag || id == elevate ? app.canvas_brush
        : id == clear_search ? app.input_brush : app.card_brush;
    FillRect(dc, &item.rcItem, behind);
    auto fill = disabled ? app.colors.input : active ? app.colors.tint : app.colors.card;
    auto border = focus || active ? app.colors.accent : app.colors.border;
    auto text_color = disabled ? app.colors.muted : app.colors.text;
    if (id == drag && !disabled) {
        fill = active ? app.colors.accent : app.colors.primary;
        border = fill;
        text_color = RGB(255,255,255);
        if (active && app.settings.dark) text_color = RGB(20,22,44);
    } else if (danger && !disabled) {
        text_color = app.colors.danger;
        if (active || id == kill_one) fill = app.colors.danger_tint;
        if (active || focus) border = app.colors.danger;
    } else if (id == clear_search) {
        fill = active ? app.colors.tint : app.colors.input;
        border = fill;
    }
    rounded(dc, item.rcItem, 8, fill, border);
    auto label = item.rcItem;
    if (id == clear_search) {
        glyph_at(dc, Glyph::close, (label.left+label.right-app.px(16))/2,
            (label.top+label.bottom-app.px(16))/2, text_color);
        return;
    }
    if (id == drag || id == refresh) {
        glyph_at(dc, id == drag ? Glyph::reticle : Glyph::refresh, label.left + app.px(10),
            (label.top+label.bottom-app.px(16))/2, text_color);
        label.left += app.px(22);
    }
    InflateRect(&label, -app.px(4), 0);
    text_at(dc, control_text(item.hwndItem), label, app.emphasis, text_color, DT_CENTER);
}

LRESULT CALLBACK appearance_subclass(HWND hwnd, UINT message, WPARAM wp, LPARAM lp, UINT_PTR, DWORD_PTR) {
    if (message == WM_MOUSEMOVE && !GetPropW(hwnd, L"TaskKiller.Hot")) {
        SetPropW(hwnd, L"TaskKiller.Hot", reinterpret_cast<HANDLE>(1));
        TRACKMOUSEEVENT tracking{sizeof(tracking), TME_LEAVE, hwnd, 0};
        TrackMouseEvent(&tracking);
        InvalidateRect(hwnd, nullptr, FALSE);
    } else if (message == WM_MOUSELEAVE || message == WM_NCDESTROY) {
        RemovePropW(hwnd, L"TaskKiller.Hot");
        if (message == WM_MOUSELEAVE) InvalidateRect(hwnd, nullptr, FALSE);
    } else if (message == WM_SETFOCUS || message == WM_KILLFOCUS) {
        InvalidateRect(app.window, nullptr, FALSE);
    }
    return DefSubclassProc(hwnd, message, wp, lp);
}

LRESULT CALLBACK checkbox_subclass(HWND hwnd, UINT message, WPARAM wp, LPARAM lp, UINT_PTR, DWORD_PTR) {
    if (message != WM_PAINT) return DefSubclassProc(hwnd, message, wp, lp);
    PAINTSTRUCT paint{};
    HDC dc = BeginPaint(hwnd, &paint);
    RECT rect{};
    GetClientRect(hwnd, &rect);
    FillRect(dc, &rect, app.card_brush);
    bool on = SendMessageW(hwnd, BM_GETCHECK, 0, 0) == BST_CHECKED;
    int width = app.px(25), height = app.px(14), y = (rect.bottom - height) / 2;
    RECT track{0,y,width,y+height};
    rounded(dc, track, 7, on ? app.colors.primary : app.colors.input,
        GetFocus() == hwnd ? app.colors.accent : on ? app.colors.primary : app.colors.border);
    int knob = app.px(8), inset = app.px(3), x = on ? width-knob-inset : inset;
    RECT thumb{x,y+inset,x+knob,y+inset+knob};
    rounded(dc, thumb, 4, on ? RGB(255,255,255) : app.colors.muted, on ? RGB(255,255,255) : app.colors.muted);
    rect.left = width + app.px(7);
    text_at(dc, control_text(hwnd), rect, app.caption, on ? app.colors.text : app.colors.muted);
    if (GetFocus() == hwnd) DrawFocusRect(dc, &rect);
    EndPaint(hwnd, &paint);
    return 0;
}

std::wstring instance_text(HWND hwnd, WPARAM index) {
    int length = static_cast<int>(SendMessageW(hwnd, CB_GETLBTEXTLEN, index, 0));
    if (length < 0) return {};
    std::wstring value(length + 1, L'\0');
    int actual = static_cast<int>(SendMessageW(hwnd, CB_GETLBTEXT, index, reinterpret_cast<LPARAM>(value.data())));
    value.resize(std::max(actual, 0));
    return value;
}

void draw_list_item(const DRAWITEMSTRUCT& item) {
    RECT rect = item.rcItem;
    bool selected = (item.itemState & ODS_SELECTED) != 0;
    bool candidate = item.CtlID == matches;
    FillRect(item.hDC, &rect, app.card_brush);
    if (selected) {
        InflateRect(&rect, -app.px(1), -app.px(1));
        rounded(item.hDC, rect, 6, app.colors.tint, app.colors.tint);
    }
    if (item.itemID == static_cast<UINT>(-1)) {
        rect.left += app.px(7);
        text_at(item.hDC, L"尚未选择实例", rect, app.font, app.colors.muted);
        return;
    }
    COLORREF color = selected ? app.colors.accent : app.colors.text;
    if (candidate && item.itemID < app.groups.size()) {
        const auto& group = app.groups[item.itemID];
        RECT count = rect;
        count.left = count.right - app.px(29);
        count.right -= app.px(6);
        InflateRect(&count, 0, -app.px(6));
        rounded(item.hDC, count, 6, app.colors.input, app.colors.input);
        text_at(item.hDC, std::to_wstring(group.ids.size()), count, app.caption, app.colors.muted, DT_CENTER);
        rect.left += app.px(9);
        rect.right = count.left - app.px(5);
        text_at(item.hDC, group.name, rect, selected ? app.emphasis : app.font, color);
    } else if (!candidate) {
        rect.left += app.px(7);
        rect.right -= app.px(4);
        text_at(item.hDC, instance_text(item.hwndItem, item.itemID), rect, app.font, color);
    }
}

LRESULT CALLBACK instances_subclass(HWND hwnd, UINT message, WPARAM wp, LPARAM lp, UINT_PTR, DWORD_PTR) {
    if (message != WM_PAINT) {
        auto result = DefSubclassProc(hwnd, message, wp, lp);
        if (message == CB_SETCURSEL || message == CB_RESETCONTENT || message == CB_SHOWDROPDOWN ||
            message == WM_SETFOCUS || message == WM_KILLFOCUS || message == WM_ENABLE)
            InvalidateRect(hwnd, nullptr, FALSE);
        return result;
    }
    PAINTSTRUCT paint{};
    HDC dc = BeginPaint(hwnd, &paint);
    RECT rect{};
    GetClientRect(hwnd, &rect);
    FillRect(dc, &rect, app.card_brush);
    bool enabled = IsWindowEnabled(hwnd);
    bool active = GetFocus() == hwnd || SendMessageW(hwnd, CB_GETDROPPEDSTATE, 0, 0);
    rounded(dc, rect, 8, app.colors.input, enabled && active ? app.colors.accent : app.colors.border);
    auto index = SendMessageW(hwnd, CB_GETCURSEL, 0, 0);
    auto label = rect;
    label.left += app.px(9);
    label.right -= app.px(30);
    text_at(dc, index == CB_ERR ? L"尚未选择实例" : instance_text(hwnd, index), label,
        app.font, enabled && index != CB_ERR ? app.colors.text : app.colors.muted);
    text_at(dc, L"⌄", {label.right, rect.top - app.px(3), rect.right, rect.bottom},
        app.emphasis, enabled && active ? app.colors.accent : app.colors.muted, DT_CENTER);
    EndPaint(hwnd, &paint);
    return 0;
}

LRESULT CALLBACK results_subclass(HWND hwnd, UINT message, WPARAM wp, LPARAM lp, UINT_PTR, DWORD_PTR) {
    if (message != WM_PAINT || SendMessageW(hwnd, LB_GETCOUNT, 0, 0) != 0)
        return DefSubclassProc(hwnd, message, wp, lp);
    PAINTSTRUCT paint{};
    HDC dc = BeginPaint(hwnd, &paint);
    RECT rect{};
    GetClientRect(hwnd, &rect);
    FillRect(dc, &rect, app.card_brush);
    text_at(dc, L"没有匹配的进程", rect, app.font, app.colors.muted, DT_CENTER);
    EndPaint(hwnd, &paint);
    return 0;
}

void apply_theme() {
    app.colors = app.settings.dark ? Palette{RGB(16,20,32),RGB(25,31,48),RGB(32,39,58),RGB(51,61,84),
        RGB(235,239,253),RGB(164,177,203),RGB(177,183,255),RGB(87,91,199),
        RGB(39,47,80),RGB(255,178,195),RGB(57,35,53)}
        : Palette{RGB(241,244,250),RGB(255,255,255),RGB(245,247,252),RGB(219,225,238),
        RGB(26,34,56),RGB(87,101,127),RGB(62,68,168),RGB(71,77,181),
        RGB(234,237,253),RGB(158,44,76),RGB(252,235,241)};
    if (app.canvas_brush) DeleteObject(app.canvas_brush);
    if (app.card_brush) DeleteObject(app.card_brush);
    if (app.input_brush) DeleteObject(app.input_brush);
    app.canvas_brush = CreateSolidBrush(app.colors.canvas);
    app.card_brush = CreateSolidBrush(app.colors.card);
    app.input_brush = CreateSolidBrush(app.colors.input);
    BOOL dark = app.settings.dark;
    if (FAILED(DwmSetWindowAttribute(app.window, 20, &dark, sizeof(dark))))
        DwmSetWindowAttribute(app.window, 19, &dark, sizeof(dark));
    SetWindowPos(app.window, nullptr, 0, 0, 0, 0,
        SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    for (Id id : {search_box, matches, instances, hotkey, window_info, process_info, ancestry_info, folder_info, path_info})
        SetWindowTheme(app.c(id), dark ? L"DarkMode_Explorer" : L"Explorer", nullptr);
    app.text(theme, dark ? L"极简白" : L"暗夜黑");
    app.status_color = 0;
    RedrawWindow(app.window, nullptr, nullptr, RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN);
}

void relayout() {
    RECT client{};
    GetClientRect(app.window, &client);
    int width = MulDiv(client.right, 96, app.dpi);
    auto put = [&](Id id, int x, int y, int w, int h) {
        MoveWindow(app.c(id), app.px(x), app.px(y), app.px(std::max(1,w)), app.px(h), TRUE);
    };
    if (app.picking) {
        put(compact_title, 64, 14, width - 84, 24);
        put(compact_process, 64, 42, width - 84, 23);
        InvalidateRect(app.window, nullptr, FALSE);
        return;
    }
    constexpr int pad = 12, inset = 12;
    int right = width - pad;
    int left_end = pad + std::clamp((width - 16) / 3, 184, 328);
    int detail_start = left_end + 10;
    int content_right = right - inset, value_left = detail_start + 74;
    app.layout.discovery = box(pad, 46, left_end, 344);
    app.layout.detail = box(detail_start, 46, right, 344);
    app.layout.actions = box(pad, 352, right, 426);
    app.layout.settings = box(pad, 434, right, 508);

    put(drag, right - (app.elevated ? 102 : 222), 8, 102, 29);
    put(elevate, right - 112, 8, 112, 29);
    put(search_label, pad+inset, 56, left_end-pad-94, 26);
    put(refresh, left_end-inset-62, 56, 62, 26);
    app.layout.fields[search_box-drag] = box(pad+inset, 88, left_end-inset, 121);
    put(search_box, pad+inset+26, 95, left_end-pad-2*inset-52, 22);
    put(clear_search, left_end-inset-25, 91, 22, 26);
    put(matches, pad+inset, 128, left_end-pad-2*inset, 189);

    put(instances_label, detail_start+inset, 92, 61, 24);
    put(instances, value_left, 88, content_right-value_left, 230);
    auto row = [&](Id label, Id value, int y) {
        int field_right = value == folder_info ? content_right-58 : content_right;
        put(label, detail_start+inset, y+3, 61, 22);
        app.layout.fields[value-drag] = box(value_left, y, field_right, y+28);
        put(value, value_left+8, y+4, field_right-value_left-16, 21);
    };
    row(window_label, window_info, 124);
    row(process_label, process_info, 158);
    row(ancestry_label, ancestry_info, 192);
    put(main_button, value_left, 226, 93, 26);
    put(chain_button, value_left+100, 226, 83, 26);
    row(folder_label, folder_info, 259);
    put(open_running_folder, content_right-50, 259, 50, 28);
    row(path_label, path_info, 293);

    put(tree, pad+89, 358, 138, 26);
    put(open_folder, content_right-158, 358, 75, 26);
    put(copy_folder, content_right-75, 358, 75, 26);
    int start = pad+inset, action_width = (content_right-start-16)/3;
    put(kill_one, start, 390, action_width, 27);
    put(kill_children, start+action_width+8, 390, action_width, 27);
    int final_action = start+2*(action_width+8);
    put(kill_name, final_action, 390, content_right-final_action, 27);

    put(hotkey_label, pad+inset, 448, 58, 22);
    app.layout.fields[hotkey-drag] = box(85,442,218,470);
    put(hotkey, 92,447,119,21);
    put(topmost, 226,443,82,26);
    put(theme, content_right-54, 442,54,28);
    put(autostart, pad+inset, 475, 92, 26);
    put(middle, 126, 475, 290, 26);
    put(status_line, pad+13, status_top, width-2*pad-13, 21);
    InvalidateRect(app.window, nullptr, FALSE);
}

void paint_main(HDC dc, const RECT& client) {
    FillRect(dc, &client, app.canvas_brush);
    if (app.picking) {
        rounded(dc, {app.px(8),app.px(7),client.right-app.px(8),client.bottom-app.px(7)},
            11, app.colors.card, app.colors.border);
        DrawIconEx(dc,app.px(18),app.px(19),app.icon,app.px(36),app.px(36),0,nullptr,DI_NORMAL);
        return;
    }

    DrawIconEx(dc,app.px(10),app.px(7),app.icon,app.px(31),app.px(31),0,nullptr,DI_NORMAL);
    text_at(dc, L"TaskKiller", box(48,6,240,38), app.title_font, app.colors.text);
    for (RECT card : {app.layout.discovery, app.layout.detail, app.layout.actions, app.layout.settings}) {
        RECT shade = card;
        OffsetRect(&shade, 0, app.px(2));
        rounded(dc, shade, 13, app.colors.input, app.colors.input);
        rounded(dc, card, 13, app.colors.card, app.colors.border);
    }
    for (Id id : {search_box, hotkey, window_info, process_info, ancestry_info, folder_info, path_info}) {
        auto frame = app.layout.fields[id-drag];
        bool focused = app.c(id) == GetFocus();
        rounded(dc,frame,8,app.colors.input,focused ? app.colors.accent : app.colors.border);
    }
    auto search_frame = app.layout.fields[search_box-drag];
    glyph_at(dc,Glyph::search,search_frame.left+app.px(8),search_frame.top+app.px(9),app.colors.muted);
    RECT keyboard{app.layout.discovery.left+app.px(13),app.px(319),app.layout.discovery.right-app.px(12),app.px(340)};
    text_at(dc,L"↑↓ 选择 · 回车锁定",keyboard,app.caption,app.colors.muted);
    RECT detail = app.layout.detail;
    detail.left += app.px(12);
    detail.top = app.px(55);
    detail.bottom = app.px(81);
    text_at(dc,L"目标详情",detail,app.heading,app.colors.text);
    RECT state = detail;
    state.right -= app.px(12);
    state.left = state.right-app.px(64);
    state.top += app.px(3);
    state.bottom -= app.px(3);
    bool locked = !app.locked.empty();
    auto tint = locked ? app.colors.tint : app.colors.input;
    rounded(dc,state,9,tint,tint);
    text_at(dc,locked ? L"已锁定" : L"未锁定",state,app.caption,locked ? app.colors.accent : app.colors.muted,DT_CENTER);
    text_at(dc,L"进程操作",box(24,358,99,384),app.heading,app.colors.text);
    auto tone = app.status_color ? app.colors.accent : app.colors.muted;
    rounded(dc,box(15,status_top+7,21,status_top+13),3,tone,tone);
}

void make_controls() {
    auto add = [&](Id id, const wchar_t* cls, const wchar_t* title, DWORD style, DWORD ex = 0) {
        HWND control = CreateWindowExW(ex, cls, title, WS_CHILD | WS_VISIBLE | style,
            0,0,0,0,app.window, reinterpret_cast<HMENU>(static_cast<INT_PTR>(id)), app.module, nullptr);
        app.controls[id - drag] = control;
        SendMessageW(control, WM_SETFONT, reinterpret_cast<WPARAM>(app.font), 0);
        return control;
    };
    auto button = [&](Id id, const wchar_t* title) {
        HWND control = add(id, L"BUTTON", title, WS_TABSTOP | BS_OWNERDRAW);
        SetWindowSubclass(control, appearance_subclass, 0, 0);
        return control;
    };
    auto label = [&](Id id, const wchar_t* title) { return add(id, L"STATIC", title, SS_LEFT | SS_NOPREFIX | SS_ENDELLIPSIS); };
    auto edit = [&](Id id, bool readonly) {
        HWND control = add(id, L"EDIT", L"", WS_TABSTOP | ES_AUTOHSCROLL | (readonly ? ES_READONLY : 0));
        SendMessageW(control,EM_SETMARGINS,EC_LEFTMARGIN | EC_RIGHTMARGIN,0);
        SetWindowSubclass(control, appearance_subclass, 0, 0);
        return control;
    };
    auto check = [&](Id id, const wchar_t* title) {
        HWND control = add(id, L"BUTTON", title, WS_TABSTOP | BS_AUTOCHECKBOX);
        SetWindowSubclass(control, checkbox_subclass, 0, 0);
    };
    SetWindowSubclass(button(drag, L"拖动准星"), drag_subclass, 0, 0);
    button(elevate, L"以管理员重启");
    if (app.elevated) ShowWindow(app.c(elevate), SW_HIDE);
    label(status_line, L"拖动准星拾取窗口，或搜索进程。");
    label(hotkey_label,L"拾取热键"); edit(hotkey, true); app.text(hotkey, hotkey_text(app.settings.modifiers, app.settings.key));
    check(topmost,L"窗口置顶"); button(theme,L"暗夜黑");
    label(search_label,L"进程搜索"); edit(search_box,false); button(clear_search,L"×"); button(refresh,L"刷新");
    SendMessageW(app.c(search_box),EM_SETCUEBANNER,FALSE,reinterpret_cast<LPARAM>(L"输入进程名"));
    add(matches,L"LISTBOX",L"",WS_TABSTOP | WS_VSCROLL | LBS_NOTIFY | LBS_NOINTEGRALHEIGHT | LBS_OWNERDRAWFIXED | LBS_HASSTRINGS);
    SetWindowSubclass(app.c(matches),results_subclass,0,0);
    label(instances_label,L"指定实例");
    add(instances,L"COMBOBOX",L"",WS_TABSTOP | WS_VSCROLL | CBS_DROPDOWNLIST | CBS_NOINTEGRALHEIGHT | CBS_OWNERDRAWFIXED | CBS_HASSTRINGS);
    SetWindowSubclass(app.c(instances),instances_subclass,0,0);
    label(window_label,L"窗口"); edit(window_info,true);
    label(process_label,L"进程"); edit(process_info,true);
    label(ancestry_label,L"主进程链"); edit(ancestry_info,true); button(main_button,L"查看主进程"); button(chain_button,L"启动链 ▾");
    label(folder_label,L"运行目录"); edit(folder_info,true); button(open_running_folder,L"打开");
    label(path_label,L"程序路径"); edit(path_info,true);
    check(tree,L"同时结束进程树"); check(autostart,L"开机启动"); check(middle,L"任务栏中键关闭窗口 (Ctrl+中键强杀)");
    button(open_folder,L"打开目录"); button(copy_folder,L"复制目录");
    button(kill_one,L"结束指定进程"); button(kill_children,L"结束所有子进程"); button(kill_name,L"结束全部同名");
    ShowWindow(label(compact_title,L""), SW_HIDE); ShowWindow(label(compact_process,L""), SW_HIDE);
    app.tip = CreateWindowExW(WS_EX_TOPMOST, TOOLTIPS_CLASSW, nullptr, WS_POPUP | TTS_ALWAYSTIP,
        CW_USEDEFAULT, CW_USEDEFAULT, CW_USEDEFAULT, CW_USEDEFAULT, app.window, nullptr, app.module, nullptr);
    TOOLINFOW tool{};
    tool.cbSize = sizeof(tool);
    tool.uFlags = TTF_IDISHWND | TTF_SUBCLASS;
    tool.hwnd = app.window;
    tool.uId = reinterpret_cast<UINT_PTR>(app.c(ancestry_info));
    tool.lpszText = LPSTR_TEXTCALLBACKW;
    SendMessageW(app.tip, TTM_ADDTOOLW, 0, reinterpret_cast<LPARAM>(&tool));
    SendMessageW(app.tip, TTM_SETMAXTIPWIDTH, 0, app.px(680));
    sync_checks();
    button_states();
}

void set_font() {
    HFONT old[]{app.font,app.emphasis,app.heading,app.title_font,app.caption};
    auto make = [](int pixels, int weight, const wchar_t* name) {
        return CreateFontW(-app.px(pixels),0,0,0,weight,FALSE,FALSE,FALSE,DEFAULT_CHARSET,OUT_DEFAULT_PRECIS,
            CLIP_DEFAULT_PRECIS,CLEARTYPE_QUALITY,DEFAULT_PITCH,name);
    };
    app.font = make(13,FW_NORMAL,L"Microsoft YaHei UI");
    app.emphasis = make(13,FW_SEMIBOLD,L"Microsoft YaHei UI");
    app.heading = make(16,FW_BOLD,L"Microsoft YaHei UI");
    app.title_font = make(20,FW_BOLD,L"Segoe UI");
    app.caption = make(12,FW_NORMAL,L"Microsoft YaHei UI");
    for (auto control : app.controls) if (control) SendMessageW(control,WM_SETFONT,reinterpret_cast<WPARAM>(app.font),TRUE);
    if (app.c(search_label)) {
        SendMessageW(app.c(search_label),WM_SETFONT,reinterpret_cast<WPARAM>(app.heading),TRUE);
        SendMessageW(app.c(compact_title),WM_SETFONT,reinterpret_cast<WPARAM>(app.heading),TRUE);
        SendMessageW(app.c(matches),LB_SETITEMHEIGHT,0,app.px(27));
        SendMessageW(app.c(instances),CB_SETITEMHEIGHT,static_cast<WPARAM>(-1),app.px(27));
        SendMessageW(app.c(instances),CB_SETITEMHEIGHT,0,app.px(29));
    }
    for (auto font : old) if (font) DeleteObject(font);
}

std::wstring action_text(UINT id) {
    if (id >= chain_first && id < chain_first + app.chain.size()) {
        const auto& node = app.chain[id-chain_first];
        return node.name + L"  (" + pid_text(node.id) + L")";
    }
    switch(id) {
    case menu_show: return L"显示主窗口";
    case menu_pick: return L"悬浮拾取窗口 (" + hotkey_text(app.settings.modifiers, app.settings.key) + L")";
    case menu_topmost: return L"窗口置顶";
    case menu_autostart: return L"开机启动";
    case menu_middle: return L"任务栏中键关闭窗口 (Ctrl+中键强杀)";
    case menu_theme: return app.settings.dark ? L"切换为极简白皮肤" : L"切换为暗夜黑皮肤";
    case menu_exit: return L"退出 TaskKiller";
    default: return L"";
    }
}

UINT popup(const std::vector<UINT>& items, POINT point) {
    HMENU menu = CreatePopupMenu();
    for (UINT command : items) {
        if (!command) { AppendMenuW(menu, MF_SEPARATOR, 0, nullptr); continue; }
        auto name = action_text(command);
        bool checked = (command == menu_topmost && app.settings.topmost)
            || (command == menu_autostart && app.settings.autostart)
            || (command == menu_middle && app.settings.middle);
        MENUITEMINFOW row{};
        row.cbSize = sizeof(row);
        row.fMask = MIIM_ID | MIIM_STRING | MIIM_FTYPE | MIIM_STATE;
        row.fType = app.settings.dark ? MFT_OWNERDRAW : MFT_STRING;
        row.fState = checked ? MFS_CHECKED : MFS_UNCHECKED;
        row.wID = command;
        row.dwTypeData = name.data();
        InsertMenuItemW(menu, GetMenuItemCount(menu), TRUE, &row);
    }
    SetForegroundWindow(app.window);
    UINT command = TrackPopupMenu(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_NONOTIFY, point.x, point.y, 0, app.window, nullptr);
    DestroyMenu(menu);
    PostMessageW(app.window, WM_NULL, 0, 0);
    return command;
}

void on_taskbar_status(const std::wstring& message, bool closed) {
    std::lock_guard lock(app.report_lock);
    app.report = message;
    app.report_success = closed;
    PostMessageW(app.window, status_message, 0, 0);
}

void set_middle() {
    if (app.settings.middle) taskbar::start(app.module, on_taskbar_status);
    else taskbar::pause();
    sync_checks();
    persist();
}

void toggle_autostart() {
    bool next = !app.settings.autostart;
    if (!set_autostart(next, app.executable)) {
        sync_checks();
        app.set_status(L"无法更新开机启动设置。", RGB(180,45,55));
        return;
    }
    app.settings.autostart = next;
    sync_checks();
    persist();
    app.set_status(next ? L"已开启开机启动。" : L"已关闭开机启动。", app.colors.accent);
}

void tray_command(UINT command) {
    switch (command) {
    case menu_show: show_main(); break;
    case menu_pick: begin_picker(false); break;
    case menu_topmost: app.settings.topmost = !app.settings.topmost; sync_checks(); apply_topmost(); persist(); break;
    case menu_autostart: toggle_autostart(); break;
    case menu_middle: app.settings.middle = !app.settings.middle; set_middle(); break;
    case menu_theme: app.settings.dark = !app.settings.dark; apply_theme(); persist(); break;
    case menu_exit: DestroyWindow(app.window); break;
    }
}

void animate_frame() {
    ULONGLONG elapsed = GetTickCount64() - app.animation_started;
    if (elapsed >= 175) {
        close_animation();
        if (!app.exiting && !IsWindowVisible(app.window)) SetTimer(app.window, trim_timer, 200, nullptr);
        return;
    }
    double t = static_cast<double>(elapsed)/175, curve = t*t*(3-2*t);
    auto mix = [&](LONG a, LONG b) { return static_cast<int>(a + (b-a)*curve); };
    int left = mix(app.animation_from.left, app.animation_to.left), top = mix(app.animation_from.top, app.animation_to.top);
    int right = mix(app.animation_from.right, app.animation_to.right), bottom = mix(app.animation_from.bottom, app.animation_to.bottom);
    SetLayeredWindowAttributes(app.ghost, 0, static_cast<BYTE>(250 - 205*curve), LWA_ALPHA);
    SetWindowPos(app.ghost, HWND_TOPMOST, left, top, std::max(1,right-left), std::max(1,bottom-top), SWP_NOACTIVATE | SWP_SHOWWINDOW);
    InvalidateRect(app.ghost, nullptr, FALSE);
}

void hide_main(bool animate) {
    if (app.picking) end_picker(false);
    if (!IsWindowVisible(app.window) || app.animating) return;
    if (IsIconic(app.window)) {
        WINDOWPLACEMENT placement{sizeof(WINDOWPLACEMENT)};
        if (GetWindowPlacement(app.window, &placement)) {
            HMONITOR monitor = MonitorFromWindow(app.window, MONITOR_DEFAULTTONEAREST);
            MONITORINFO info{sizeof(MONITORINFO)};
            if (GetMonitorInfoW(monitor, &info)) {
                auto rect = placement.rcNormalPosition;
                OffsetRect(&rect, info.rcWork.left - info.rcMonitor.left, info.rcWork.top - info.rcMonitor.top);
                app.normal = rect;
            }
        }
    } else store_placement();
    persist();
    app.animation_from = app.normal;
    int width = app.normal.right - app.normal.left, height = app.normal.bottom - app.normal.top;
    if (animate && !IsIconic(app.window) && width > 0 && height > 0) {
        HDC screen = GetDC(nullptr), target = screen ? CreateCompatibleDC(screen) : nullptr;
        app.frame_size = {std::min(width, 360), std::min(height, 360)};
        if (target) app.frame = CreateCompatibleBitmap(screen, app.frame_size.cx, app.frame_size.cy);
        if (app.frame) {
            auto old = SelectObject(target, app.frame);
            SetStretchBltMode(target, HALFTONE);
            StretchBlt(target, 0, 0, app.frame_size.cx, app.frame_size.cy, screen,
                app.normal.left, app.normal.top, width, height, SRCCOPY);
            SelectObject(target, old);
        }
        if (target) DeleteDC(target);
        if (screen) ReleaseDC(nullptr, screen);

        NOTIFYICONIDENTIFIER id{};
        id.cbSize = sizeof(id);
        id.hWnd = app.window;
        id.uID = 1;
        if (FAILED(Shell_NotifyIconGetRect(&id, &app.animation_to))) {
            RECT area{};
            SystemParametersInfoW(SPI_GETWORKAREA, 0, &area, 0);
            app.animation_to = {area.right-42, area.bottom-18, area.right-24, area.bottom};
        }
        app.ghost = CreateWindowExW(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_LAYERED | WS_EX_TRANSPARENT,
            ghost_class, L"", WS_POPUP, app.normal.left, app.normal.top, width, height, nullptr, nullptr, app.module, nullptr);
        app.animating = app.ghost != nullptr;
        app.animation_started = GetTickCount64();
        if (app.animating) animate_frame();
    }
    ShowWindow(app.window, SW_HIDE);
    if (app.animating) SetTimer(app.window, animate_timer, 15, nullptr);
    else {
        close_animation();
        SetTimer(app.window, trim_timer, 200, nullptr);
    }
}

void show_main() {
    if (app.animating) close_animation();
    KillTimer(app.window, trim_timer);
    ShowWindow(app.window, SW_RESTORE);
    apply_topmost();
    SetForegroundWindow(app.window);
}

LRESULT CALLBACK overlay_proc(HWND hwnd, UINT message, WPARAM wp, LPARAM lp) {
    if (message == WM_NCHITTEST) return HTTRANSPARENT;
    return DefWindowProcW(hwnd, message, wp, lp);
}

LRESULT CALLBACK ghost_proc(HWND hwnd, UINT message, WPARAM wp, LPARAM lp) {
    if (message == WM_NCHITTEST) return HTTRANSPARENT;
    if (message == WM_PAINT) {
        PAINTSTRUCT paint{};
        HDC dc = BeginPaint(hwnd, &paint);
        RECT rect{};
        GetClientRect(hwnd, &rect);
        HDC source = app.frame ? CreateCompatibleDC(dc) : nullptr;
        if (source) {
            auto old = SelectObject(source, app.frame);
            StretchBlt(dc, 0, 0, rect.right, rect.bottom, source, 0, 0, app.frame_size.cx, app.frame_size.cy, SRCCOPY);
            SelectObject(source, old);
            DeleteDC(source);
        } else FillRect(dc, &rect, app.canvas_brush);
        EndPaint(hwnd, &paint);
        return 0;
    }
    return DefWindowProcW(hwnd, message, wp, lp);
}

void command(UINT id, UINT code) {
    switch (id) {
    case elevate: {
        auto executable = executable_path();
        store_placement();
        persist();
        auto result = ShellExecuteW(app.window, L"runas", executable.c_str(), nullptr, nullptr, SW_SHOWNORMAL);
        if (reinterpret_cast<intptr_t>(result) > 32) DestroyWindow(app.window);
        break;
    }
    case search_box:
        if (code == EN_CHANGE && !app.updating) { clear_lock(); fill_suggestions(); }
        else if (code == EN_SETFOCUS && app.locked.empty()) { app.processes = snapshot(); fill_suggestions(); }
        break;
    case matches:
        if (code == LBN_SELCHANGE || code == LBN_DBLCLK) commit_suggestion();
        break;
    case clear_search: app.processes = snapshot(); app.text(search_box,L""); clear_lock(); fill_suggestions(); SetFocus(app.c(search_box)); break;
    case refresh: refresh_processes(); break;
    case instances:
        if (code == CBN_SELCHANGE) {
            auto idx = SendMessageW(app.c(instances), CB_GETCURSEL, 0, 0);
            if (idx >= 0 && static_cast<size_t>(idx) < app.instance_ids.size()) {
                app.selected = inspect(app.instance_ids[idx], nullptr, app.processes);
                update_details();
            }
        }
        break;
    case hotkey:
        if (code == EN_SETFOCUS) { app.typing = true; app.text(hotkey,L"按键录入，Esc 取消"); }
        else if (code == EN_KILLFOCUS) {
            app.typing = false;
            app.text(hotkey, hotkey_text(app.settings.modifiers, app.settings.key));
        }
        break;
    case topmost: tray_command(menu_topmost); break;
    case autostart: tray_command(menu_autostart); break;
    case middle: tray_command(menu_middle); break;
    case theme: tray_command(menu_theme); break;
    case tree: app.settings.tree = SendMessageW(app.c(tree), BM_GETCHECK, 0, 0) == BST_CHECKED; persist(); break;
    case open_folder: reveal_path(); break;
    case open_running_folder: open_running_directory(); break;
    case copy_folder: copy_path(); break;
    case kill_one: terminate_selection(KillMode::selected); break;
    case kill_children: terminate_selection(KillMode::children); break;
    case kill_name: terminate_selection(KillMode::same_name); break;
    case main_button:
        if (!app.chain.empty()) { auto node = app.chain[main_process(app.chain)]; jump_to(node); }
        break;
    case chain_button: {
        std::vector<UINT> entries;
        for (size_t i = 0; i < app.chain.size(); ++i) entries.push_back(chain_first + static_cast<UINT>(i));
        RECT anchor{};
        GetWindowRect(app.c(chain_button), &anchor);
        UINT chosen = popup(entries, {anchor.left, anchor.bottom});
        if (chosen >= chain_first && chosen - chain_first < app.chain.size()) {
            auto node = app.chain[chosen-chain_first];
            jump_to(node);
        }
        break;
    }
    }
}

bool key_message(const MSG& msg) {
    if (msg.message != WM_KEYDOWN && msg.message != WM_SYSKEYDOWN) return false;
    if (msg.hwnd != app.window && !IsChild(app.window,msg.hwnd)) return false;
    UINT key = static_cast<UINT>(msg.wParam);
    if (app.typing && msg.hwnd == app.c(hotkey)) {
        if (key == VK_ESCAPE) {
            app.text(hotkey, hotkey_text(app.settings.modifiers, app.settings.key));
            SetFocus(app.window);
            return true;
        }
        if (key == VK_CONTROL || key == VK_MENU || key == VK_SHIFT || key == VK_LWIN || key == VK_RWIN ||
            (key >= VK_LSHIFT && key <= VK_RMENU)) return true;
        UINT mods = 0;
        if (GetKeyState(VK_CONTROL) < 0) mods |= MOD_CONTROL;
        if (GetKeyState(VK_MENU) < 0) mods |= MOD_ALT;
        if (GetKeyState(VK_SHIFT) < 0) mods |= MOD_SHIFT;
        if (!mods && (key < VK_F1 || key > VK_F24)) { app.set_status(L"请输入组合键，或使用 F1 至 F24。"); return true; }
        if (!register_hotkey(mods, key)) { app.set_status(L"该热键已被占用。", RGB(180,45,55)); return true; }
        app.settings.modifiers = mods;
        app.settings.key = key;
        app.text(hotkey, hotkey_text(mods, key));
        SetFocus(app.window);
        persist();
        notify(NIM_MODIFY);
        app.set_status(L"已更新拾取热键。");
        return true;
    }
    if (key == VK_ESCAPE) {
        if (app.picking) end_picker(false);
        else if (SendMessageW(app.c(instances), CB_GETDROPPEDSTATE, 0, 0)) SendMessageW(app.c(instances), CB_SHOWDROPDOWN, FALSE, 0);
        else hide_main(true);
        return true;
    }
    if (msg.message == WM_SYSKEYDOWN && key == VK_F4 && !app.picking) {
        DestroyWindow(app.window);
        return true;
    }
    if (!app.picking && key == 'F' && GetKeyState(VK_CONTROL) < 0) {
        SetFocus(app.c(search_box));
        SendMessageW(app.c(search_box), EM_SETSEL, 0, -1);
        return true;
    }
    if (msg.hwnd == app.c(search_box)) {
        if (key == VK_UP || key == VK_DOWN) {
            int row = static_cast<int>(SendMessageW(app.c(matches), LB_GETCURSEL, 0, 0));
            int count = static_cast<int>(app.groups.size());
            if (count) SendMessageW(app.c(matches), LB_SETCURSEL, std::clamp(row + (key == VK_UP ? -1 : 1), 0, count-1), 0);
            return true;
        }
        if ((key == VK_TAB || key == VK_RETURN) && app.locked.empty() && !app.groups.empty()) {
            commit_suggestion();
            return true;
        }
    } else if (msg.hwnd == app.c(matches) && key == VK_RETURN) { commit_suggestion(); return true; }
    return false;
}

LRESULT CALLBACK main_proc(HWND hwnd, UINT message, WPARAM wp, LPARAM lp) {
    if (instance_guard.replacement(message)) {
        EndMenu();
        DestroyWindow(hwnd);
        return 0;
    }
    if (message == app.taskbar_created && app.taskbar_created) { notify(NIM_ADD); taskbar::refresh(); return 0; }
    switch(message) {
    case WM_SYSCOMMAND:
        if ((wp & 0xfff0) == SC_MINIMIZE) { hide_main(false); return 0; }
        break;
    case WM_SIZE:
        if (wp == SIZE_MINIMIZED && !app.picking) hide_main(false);
        else if (app.c(drag)) relayout();
        return 0;
    case WM_GETMINMAXINFO:
        if (!app.picking) {
            RECT bounds{0,0,app.px(width_min),app.px(height_main)};
            AdjustWindowRectExForDpi(&bounds, WS_OVERLAPPEDWINDOW & ~(WS_MAXIMIZEBOX), FALSE, 0, app.dpi);
            auto mm = reinterpret_cast<MINMAXINFO*>(lp);
            mm->ptMinTrackSize = {bounds.right-bounds.left,bounds.bottom-bounds.top};
        }
        return 0;
    case WM_DPICHANGED: {
        app.dpi = HIWORD(wp);
        set_font();
        auto rect = reinterpret_cast<RECT*>(lp);
        SetWindowPos(hwnd,nullptr,rect->left,rect->top,rect->right-rect->left,rect->bottom-rect->top,SWP_NOZORDER|SWP_NOACTIVATE);
        relayout();
        return 0;
    }
    case WM_COMMAND: command(LOWORD(wp),HIWORD(wp)); return 0;
    case WM_NOTIFY: {
        auto notice = reinterpret_cast<NMHDR*>(lp);
        if (notice->code == TTN_GETDISPINFOW) reinterpret_cast<NMTTDISPINFOW*>(lp)->lpszText = const_cast<wchar_t*>(app.chain_tip.c_str());
        return 0;
    }
    case WM_CTLCOLOREDIT:
    case WM_CTLCOLORLISTBOX:
    case WM_CTLCOLORSTATIC: {
        HDC dc = reinterpret_cast<HDC>(wp);
        HWND control = reinterpret_cast<HWND>(lp);
        bool input = control == app.c(search_box) || control == app.c(hotkey) ||
            control == app.c(window_info) || control == app.c(process_info)
            || control == app.c(ancestry_info) || control == app.c(folder_info) || control == app.c(path_info);
        bool status = control == app.c(status_line);
        bool muted = status || control == app.c(compact_process) || control == app.c(hotkey_label)
            || (GetDlgCtrlID(control) >= instances_label && GetDlgCtrlID(control) <= path_label && !input);
        auto color = muted ? app.colors.muted : app.colors.text;
        if (status && app.status_color) color = app.status_color == app.colors.accent ? app.colors.accent : app.colors.danger;
        SetTextColor(dc, color);
        SetBkColor(dc, input ? app.colors.input : status ? app.colors.canvas : app.colors.card);
        return reinterpret_cast<LRESULT>(input ? app.input_brush : status ? app.canvas_brush : app.card_brush);
    }
    case WM_ERASEBKGND: return 1;
    case WM_PAINT: {
        PAINTSTRUCT paint{};
        HDC dc = BeginPaint(hwnd,&paint);
        RECT rect{};
        GetClientRect(hwnd,&rect);
        if (app.canvas_brush) paint_main(dc,rect);
        EndPaint(hwnd,&paint);
        return 0;
    }
    case WM_MEASUREITEM: {
        auto& data = *reinterpret_cast<MEASUREITEMSTRUCT*>(lp);
        if (data.CtlType == ODT_LISTBOX || data.CtlType == ODT_COMBOBOX) {
            data.itemHeight = app.px(29);
            return TRUE;
        }
        if (data.CtlType != ODT_MENU) break;
        auto label = action_text(data.itemID);
        HDC dc = GetDC(hwnd);
        auto font = SelectObject(dc, app.font);
        SIZE size{};
        GetTextExtentPoint32W(dc,label.c_str(),static_cast<int>(label.size()),&size);
        SelectObject(dc,font);
        ReleaseDC(hwnd,dc);
        data.itemWidth = size.cx + app.px(37);
        data.itemHeight = std::max<LONG>(size.cy + app.px(7), app.px(25));
        return TRUE;
    }
    case WM_DRAWITEM: {
        auto& data = *reinterpret_cast<DRAWITEMSTRUCT*>(lp);
        if (data.CtlType == ODT_BUTTON) { draw_control(data); return TRUE; }
        if (data.CtlType == ODT_LISTBOX || data.CtlType == ODT_COMBOBOX) { draw_list_item(data); return TRUE; }
        if (data.CtlType == ODT_MENU) {
            auto brush = CreateSolidBrush(data.itemState & ODS_SELECTED ? app.colors.accent : app.colors.input);
            FillRect(data.hDC, &data.rcItem, brush);
            DeleteObject(brush);
            RECT rect = data.rcItem;
            rect.left += app.px(7);
            auto label = std::wstring(data.itemState & ODS_CHECKED ? L"✓  " : L"     ") + action_text(data.itemID);
            auto font = SelectObject(data.hDC,app.font);
            SetBkMode(data.hDC,TRANSPARENT); SetTextColor(data.hDC,app.colors.text);
            DrawTextW(data.hDC,label.c_str(),-1,&rect,DT_SINGLELINE|DT_VCENTER|DT_NOPREFIX);
            SelectObject(data.hDC,font);
            return TRUE;
        }
        break;
    }
    case WM_TIMER:
        if (wp == pick_timer) {
            if (GetAsyncKeyState(VK_ESCAPE) < 0) end_picker(false);
            else poll_picker();
        } else if (wp == animate_timer) animate_frame();
        else if (wp == trim_timer) {
            KillTimer(hwnd, trim_timer);
            if (!IsWindowVisible(hwnd)) EmptyWorkingSet(GetCurrentProcess());
        }
        return 0;
    case WM_LBUTTONUP: if (app.picking && app.dragging) { end_picker(true); return 0; } break;
    case WM_LBUTTONDOWN: {
        POINT point{GET_X_LPARAM(lp), GET_Y_LPARAM(lp)};
        for (Id id : {search_box, hotkey}) {
            if (!app.picking && PtInRect(&app.layout.fields[id-drag], point)) {
                SetFocus(app.c(id));
                return 0;
            }
        }
        break;
    }
    case WM_CAPTURECHANGED: if (app.picking && app.dragging) end_picker(false); return 0;
    case WM_HOTKEY: if (static_cast<int>(wp) == app.registered_hotkey && !app.typing) begin_picker(false); return 0;
    case pick_message: if (app.picking) end_picker(wp != 0); return 0;
    case status_message: {
        std::lock_guard lock(app.report_lock);
        app.set_status(app.report, app.report_success ? app.colors.accent : RGB(190,102,25));
        return 0;
    }
    case tray_message:
        if (wp == 1 && lp == WM_LBUTTONUP) show_main();
        else if (wp == 1 && (lp == WM_RBUTTONUP || lp == WM_CONTEXTMENU)) {
            POINT point{}; GetCursorPos(&point);
            tray_command(popup({menu_show,menu_pick,0,menu_topmost,menu_autostart,menu_middle,menu_theme,0,menu_exit},point));
            PostMessageW(hwnd,WM_NULL,0,0);
            if (!IsWindowVisible(hwnd) && !app.exiting) SetTimer(hwnd, trim_timer, 200, nullptr);
        }
        return 0;
    case WM_MOVE: case WM_EXITSIZEMOVE:
        if (message == WM_EXITSIZEMOVE) { store_placement(); persist(); }
        break;
    case WM_DISPLAYCHANGE: taskbar::refresh(); break;
    case WM_CLOSE: hide_main(true); return 0;
    case WM_ENDSESSION: if (wp) { store_placement(); persist(); DestroyWindow(hwnd); } return 0;
    case WM_DESTROY:
        if (app.exiting) return 0;
        app.exiting = true;
        if (!app.picking) store_placement();
        persist();
        close_animation();
        if (app.picker_hook) UnhookWindowsHookEx(app.picker_hook);
        release_runtime();
        taskbar::stop();
        if (app.outline) DestroyWindow(app.outline);
        for (auto font : {app.font,app.emphasis,app.heading,app.title_font,app.caption}) if (font) DeleteObject(font);
        if (app.canvas_brush) DeleteObject(app.canvas_brush);
        if (app.card_brush) DeleteObject(app.card_brush);
        if (app.input_brush) DeleteObject(app.input_brush);
        if (app.outline_brush) DeleteObject(app.outline_brush);
        PostQuitMessage(0);
        return 0;
    }
    return DefWindowProcW(hwnd,message,wp,lp);
}

HANDLE start_test_process(const wchar_t* arguments, DWORD& child_pid) {
    auto path = executable_path();
    std::wstring command = L"\"" + path + L"\" " + arguments;
    STARTUPINFOW start{};
    start.cb = sizeof(start);
    PROCESS_INFORMATION child{};
    if (!CreateProcessW(path.c_str(), command.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW,
        nullptr, nullptr, &start, &child)) return nullptr;
    CloseHandle(child.hThread);
    child_pid = child.dwProcessId;
    return child.hProcess;
}

bool self_test_tree() {
    DWORD parent_pid = 0;
    HANDLE parent = start_test_process(L"--test-parent", parent_pid);
    if (!parent) return false;
    std::vector<Identity> children;
    Target target;
    for (int i = 0; i < 45 && children.empty(); ++i) {
        auto all = snapshot();
        target = inspect(parent_pid, nullptr, all);
        children = plan_kill(target, KillMode::children, false, all);
        if (children.empty()) Sleep(65);
    }
    std::wstring error;
    bool passed = children.size() == 1 && execute_kill(children, error) == 1
        && WaitForSingleObject(parent, 0) == WAIT_TIMEOUT;
    std::wstring parent_error;
    if (target.created) passed = execute_kill({{target.id, target.created}}, parent_error) == 1 && passed;
    if (WaitForSingleObject(parent, 1000) == WAIT_TIMEOUT) TerminateProcess(parent, 1);
    CloseHandle(parent);
    return passed;
}
}

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE, LPWSTR arguments, int) {
    if (lstrcmpW(arguments,L"--test-child") == 0) { Sleep(12000); return 0; }
    if (lstrcmpW(arguments,L"--test-parent") == 0) {
        DWORD child_pid = 0;
        HANDLE child = start_test_process(L"--test-child", child_pid);
        if (!child) return 1;
        Sleep(12000);
        if (WaitForSingleObject(child, 0) == WAIT_TIMEOUT) TerminateProcess(child, 1);
        CloseHandle(child);
        return 0;
    }
    if (lstrcmpW(arguments,L"--self-test") == 0) {
        bool ok = self_test() && self_test_tree();
        const char* message = ok ? "PASS: native process query, search, ancestry, isolated process termination, hotkeys and taskbar matching.\r\n" : "FAIL: native self-test.\r\n";
        DWORD discarded = 0;
        WriteFile(GetStdHandle(STD_OUTPUT_HANDLE), message, static_cast<DWORD>(strlen(message)), &discarded, nullptr);
        return ok ? 0 : 1;
    }
    if (lstrcmpW(arguments,L"--probe-taskbar") == 0) return taskbar::probe() ? 0 : 1;
    app.executable = executable_path();
    if (!instance_guard.begin(app.executable) || !instance_guard.acquire()) {
        MessageBoxW(nullptr,L"无法接替正在运行的 TaskKiller，请关闭旧实例后重试。",
            L"TaskKiller",MB_OK | MB_ICONWARNING);
        return 1;
    }
    auto set_dpi = reinterpret_cast<BOOL (WINAPI*)(HANDLE)>(GetProcAddress(GetModuleHandleW(L"user32.dll"),"SetProcessDpiAwarenessContext"));
    if (!set_dpi || !set_dpi(reinterpret_cast<HANDLE>(static_cast<intptr_t>(-4)))) SetProcessDPIAware();
    INITCOMMONCONTROLSEX common{sizeof(common),ICC_STANDARD_CLASSES | ICC_WIN95_CLASSES};
    InitCommonControlsEx(&common);
    app.module = instance;
    app.icon = LoadIconW(instance,MAKEINTRESOURCEW(1));
    if (!app.icon) app.icon = LoadIconW(nullptr,IDI_APPLICATION);
    app.ini_path = directory(app.executable) + L"\\taskkiller.ini";
    app.settings = load_settings(app.ini_path);
    set_autostart(app.settings.autostart, app.executable);
    app.elevated = running_elevated();
    app.outline_brush = CreateSolidBrush(RGB(230,36,54));
    app.taskbar_created = RegisterWindowMessageW(L"TaskbarCreated");
    WNDCLASSW cls{};
    cls.hInstance = instance;
    cls.hIcon = app.icon;
    cls.hCursor = LoadCursorW(nullptr,IDC_ARROW);
    cls.lpszClassName = app_class;
    cls.lpfnWndProc = main_proc;
    if (!RegisterClassW(&cls)) return 1;
    cls.lpszClassName = overlay_class;
    cls.lpfnWndProc = overlay_proc;
    cls.hbrBackground = app.outline_brush;
    RegisterClassW(&cls);
    cls.lpszClassName = ghost_class;
    cls.lpfnWndProc = ghost_proc;
    cls.hbrBackground = nullptr;
    RegisterClassW(&cls);

    constexpr DWORD style = (WS_OVERLAPPEDWINDOW & ~WS_MAXIMIZEBOX) | WS_CLIPCHILDREN;
    RECT saved = app.settings.placement;
    RECT initial{saved.left,saved.top,saved.left+std::max<long>(width_min,saved.right),
        saved.top+std::max<long>(height_main,saved.bottom)};
    bool on_screen = app.settings.has_position && MonitorFromRect(&initial,MONITOR_DEFAULTTONULL);
    app.window = CreateWindowExW(0,app_class,L"TaskKiller V1.2",style,on_screen ? saved.left : CW_USEDEFAULT,
        on_screen ? saved.top : CW_USEDEFAULT,width_min,height_main,nullptr,nullptr,instance,nullptr);
    if (!app.window) return 1;
    app.dpi = GetDpiForWindow(app.window);
    make_controls();
    set_font();
    apply_theme();
    RECT size{0,0,app.px(width_min),app.px(height_main)};
    AdjustWindowRectExForDpi(&size,style,FALSE,0,app.dpi);
    int width = std::max(size.right-size.left, app.settings.has_size ? saved.right : 0L);
    int height = std::max(size.bottom-size.top, app.settings.has_size ? saved.bottom : 0L);
    RECT position{};
    GetWindowRect(app.window,&position);
    MONITORINFO monitor{sizeof(monitor)};
    if (GetMonitorInfoW(MonitorFromPoint({position.left,position.top},MONITOR_DEFAULTTONEAREST),&monitor)) {
        const auto& work = monitor.rcWork;
        position.left = std::clamp(position.left,work.left,std::max(work.left,work.right-width));
        position.top = std::clamp(position.top,work.top,std::max(work.top,work.bottom-height));
    }
    SetWindowPos(app.window,nullptr,position.left,position.top,width,height,SWP_NOZORDER|SWP_NOACTIVATE);
    app.outline = CreateWindowExW(WS_EX_TOOLWINDOW|WS_EX_NOACTIVATE|WS_EX_TRANSPARENT|WS_EX_LAYERED,
        overlay_class,L"",WS_POPUP,0,0,0,0,nullptr,nullptr,instance,nullptr);
    SetLayeredWindowAttributes(app.outline,0,230,LWA_ALPHA);
    apply_topmost();
    app.processes = snapshot();
    fill_suggestions();
    acquire_runtime();
    if (!instance_guard.ready(app.window)) { DestroyWindow(app.window); return 1; }
    ShowWindow(app.window,SW_SHOWNORMAL);
    store_placement();
    persist();
    MSG message{};
    int result;
    while ((result = GetMessageW(&message,nullptr,0,0)) > 0) {
        if (key_message(message)) continue;
        if (IsWindowVisible(app.window) && (message.hwnd == app.window || IsChild(app.window,message.hwnd))
            && IsDialogMessageW(app.window,&message)) continue;
        TranslateMessage(&message);
        DispatchMessageW(&message);
    }
    return result < 0 ? 1 : static_cast<int>(message.wParam);
}
