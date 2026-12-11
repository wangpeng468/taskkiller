#include "NativeHandoff.h"
#include "NativeTaskbar.h"
#include <shellapi.h>
#include <psapi.h>
#include <mutex>

namespace {
constexpr int hotkey_id = 0x5854;
constexpr UINT notify_message = WM_APP + 1, handoff_message = WM_APP + 2;
constexpr wchar_t tray_class[] = L"XTaskKiller.Tray";
native_handoff::Instance instance_guard;
native_handoff::Session session;
native_handoff::Handoff handoff;
std::mutex session_lock;
std::wstring main_exe;
HWND window;
HINSTANCE module;
HICON owned_icon;
NOTIFYICONDATAW icon{};
UINT taskbar_created;
bool active;

void status(const std::wstring& text, bool closed) {
    std::lock_guard lock(session_lock);
    session.status = native_handoff::utf8(closed ? L"已通过任务栏中键关闭文件夹：" + text : text);
    session.tone = closed ? 2 : 3;
}

void acquire() {
    Shell_NotifyIconW(NIM_ADD, &icon);
    if (!RegisterHotKey(window, hotkey_id, session.modifiers | MOD_NOREPEAT, session.key)) {
        std::lock_guard lock(session_lock);
        session.status = "热键 [" + session.hotkey_display + "] 已被占用，请更换";
        session.tone = 4;
    }
    if (session.middle_click) taskbar::start(module, status);
    active = true;
}

void release() {
    if (!active) return;
    active = false;
    UnregisterHotKey(window, hotkey_id);
    taskbar::pause();
    Shell_NotifyIconW(NIM_DELETE, &icon);
}

void open(const wchar_t* command) {
    if (handoff.waiting()) return;
    if (lstrcmpW(command, L"Menu") == 0) SetForegroundWindow(window);
    handoff.begin(window, handoff_message, main_exe, std::wstring(L"--tray-handoff-") + command);
}

LRESULT CALLBACK window_proc(HWND hwnd, UINT message, WPARAM wp, LPARAM lp) {
    if (instance_guard.replacement(message) || message == WM_CLOSE || (message == WM_ENDSESSION && wp)) {
        PostQuitMessage(0);
        return 0;
    }
    if (active) {
        if (message == handoff_message) {
            native_handoff::Session snapshot;
            {
                std::lock_guard lock(session_lock);
                snapshot = session;
            }
            if (handoff.commit(snapshot, true, release, acquire)) PostQuitMessage(0);
        } else if (message == taskbar_created) {
            Shell_NotifyIconW(NIM_ADD, &icon);
            taskbar::refresh();
        } else if (message == WM_DISPLAYCHANGE || message == WM_SETTINGCHANGE) taskbar::refresh();
        else if (message == WM_HOTKEY && wp == hotkey_id) open(L"Pick");
        else if (message == notify_message && wp == icon.uID) {
            if (lp == WM_LBUTTONUP) open(L"Show");
            else if (lp == WM_RBUTTONUP || lp == WM_CONTEXTMENU) open(L"Menu");
        }
    }
    return DefWindowProcW(hwnd, message, wp, lp);
}
}

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE, LPWSTR args, int) {
    if (lstrcmpW(args, L"--self-test") == 0) return taskbar::self_test() ? 0 : 1;
    int argc = 0;
    LPWSTR* argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    if (!argv) return 1;
    if (argc == 3 && lstrcmpW(argv[1], L"--handoff") == 0) main_exe = argv[2];
    LocalFree(argv);
    if (main_exe.empty()) return 1;
    if (!instance_guard.begin(main_exe, true) || !native_handoff::receive(session) || !instance_guard.acquire()) return 1;

    using SetContext = BOOL (WINAPI*)(HANDLE);
    auto set_context = reinterpret_cast<SetContext>(GetProcAddress(GetModuleHandleW(L"user32.dll"), "SetProcessDpiAwarenessContext"));
    if (!set_context || !set_context(reinterpret_cast<HANDLE>(static_cast<intptr_t>(-4)))) SetProcessDPIAware();
    module = instance;
    taskbar_created = RegisterWindowMessageW(L"TaskbarCreated");
    WNDCLASSW info{};
    info.hInstance = instance;
    info.lpfnWndProc = window_proc;
    info.lpszClassName = tray_class;
    if (!RegisterClassW(&info)) return 1;
    window = CreateWindowExW(0, tray_class, L"TaskKiller", 0, 0, 0, 0, 0, nullptr, nullptr, instance, nullptr);
    if (!window) return 1;

    ExtractIconExW(main_exe.c_str(), 0, nullptr, &owned_icon, 1);
    icon.cbSize = sizeof(icon);
    icon.hWnd = window;
    icon.uID = 1;
    icon.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
    icon.uCallbackMessage = notify_message;
    icon.hIcon = owned_icon ? owned_icon : LoadIconW(nullptr, IDI_APPLICATION);
    auto tip = L"TaskKiller - 热键 " + native_handoff::utf16(session.hotkey_display);
    lstrcpynW(icon.szTip, tip.c_str(), ARRAYSIZE(icon.szTip));
    acquire();
    if (!instance_guard.ready(window)) PostQuitMessage(1);
    EmptyWorkingSet(GetCurrentProcess());

    MSG message{};
    int result;
    while ((result = GetMessageW(&message, nullptr, 0, 0)) > 0) DispatchMessageW(&message);
    release();
    taskbar::stop();
    DestroyWindow(window);
    if (owned_icon) DestroyIcon(owned_icon);
    return result < 0 ? 1 : static_cast<int>(message.wParam);
}
