#include "NativeMainSupport.h"
#include "NativeTaskbar.h"
#include <dwmapi.h>
#include <tlhelp32.h>
#include <algorithm>
#include <cwchar>
#include <cwctype>
#include <unordered_set>

namespace main_support {
namespace {
struct Handle {
    HANDLE value;
    ~Handle() { if (value && value != INVALID_HANDLE_VALUE) CloseHandle(value); }
    explicit operator bool() const { return value && value != INVALID_HANDLE_VALUE; }
};

struct KeyName { UINT key; const wchar_t* name; };
constexpr KeyName key_names[] = {
    {VK_ESCAPE,L"Escape"}, {VK_TAB,L"Tab"}, {VK_RETURN,L"Enter"}, {VK_SPACE,L"Space"}, {VK_BACK,L"Back"},
    {VK_DELETE,L"Delete"}, {VK_INSERT,L"Insert"}, {VK_HOME,L"Home"}, {VK_END,L"End"},
    {VK_PRIOR,L"PageUp"}, {VK_NEXT,L"PageDown"}, {VK_LEFT,L"Left"}, {VK_RIGHT,L"Right"},
    {VK_UP,L"Up"}, {VK_DOWN,L"Down"}, {VK_PAUSE,L"Pause"}, {VK_SNAPSHOT,L"PrintScreen"},
    {VK_ADD,L"Add"}, {VK_SUBTRACT,L"Subtract"}, {VK_MULTIPLY,L"Multiply"}, {VK_DIVIDE,L"Divide"},
    {VK_DECIMAL,L"Decimal"}, {VK_OEM_PLUS,L"Oemplus"}, {VK_OEM_MINUS,L"OemMinus"},
    {VK_OEM_COMMA,L"Oemcomma"}, {VK_OEM_PERIOD,L"OemPeriod"}, {VK_OEM_1,L"OemSemicolon"},
    {VK_OEM_2,L"OemQuestion"}, {VK_OEM_3,L"Oemtilde"}, {VK_OEM_4,L"OemOpenBrackets"},
    {VK_OEM_5,L"OemPipe"}, {VK_OEM_6,L"OemCloseBrackets"}, {VK_OEM_7,L"OemQuotes"},
    {VK_OEM_102,L"OemBackslash"}, {VK_CAPITAL,L"CapsLock"}, {VK_NUMLOCK,L"NumLock"},
    {VK_SCROLL,L"Scroll"}, {VK_APPS,L"Apps"}, {VK_VOLUME_MUTE,L"VolumeMute"},
    {VK_VOLUME_DOWN,L"VolumeDown"}, {VK_VOLUME_UP,L"VolumeUp"}, {VK_MEDIA_PLAY_PAUSE,L"MediaPlayPause"},
    {VK_MEDIA_NEXT_TRACK,L"MediaNextTrack"}, {VK_MEDIA_PREV_TRACK,L"MediaPreviousTrack"}
};

std::wstring_view trim(std::wstring_view s) {
    while (!s.empty() && iswspace(s.front())) s.remove_prefix(1);
    while (!s.empty() && iswspace(s.back())) s.remove_suffix(1);
    return s;
}

bool number(std::wstring_view text, int& value) {
    std::wstring copy(trim(text));
    if (copy.empty()) return false;
    wchar_t* end = nullptr;
    long n = wcstol(copy.c_str(), &end, 10);
    if (*end || n < -100000 || n > 100000) return false;
    value = static_cast<int>(n);
    return true;
}

UINT parse_key(std::wstring_view key) {
    if (key.size() == 1 && towupper(key[0]) >= L'A' && towupper(key[0]) <= L'Z') return towupper(key[0]);
    if (key.size() == 2 && towupper(key[0]) == L'D' && key[1] >= L'0' && key[1] <= L'9') return key[1];
    int n;
    if (key.size() > 1 && towupper(key[0]) == L'F' && number(key.substr(1), n) && n >= 1 && n <= 24)
        return VK_F1 + n - 1;
    if (key.size() == 7 && equal(key.substr(0, 6), L"NumPad") && key[6] >= L'0' && key[6] <= L'9')
        return VK_NUMPAD0 + key[6] - L'0';
    for (auto entry : key_names) if (equal(key, entry.name)) return entry.key;
    if (equal(key, L"Return")) return VK_RETURN;
    if (equal(key, L"Prior")) return VK_PRIOR;
    if (equal(key, L"Next")) return VK_NEXT;
    if (equal(key, L"Snapshot")) return VK_SNAPSHOT;
    if (equal(key, L"Oem1")) return VK_OEM_1;
    if (equal(key, L"Oem2")) return VK_OEM_2;
    if (equal(key, L"Oem3")) return VK_OEM_3;
    if (equal(key, L"Oem4")) return VK_OEM_4;
    if (equal(key, L"Oem5")) return VK_OEM_5;
    if (equal(key, L"Oem6")) return VK_OEM_6;
    if (equal(key, L"Oem7")) return VK_OEM_7;
    return number(key, n) && n > 0 && n <= 255 ? n : 0;
}

void parse_hotkey(std::wstring_view text, Settings& settings) {
    UINT mods = 0, key = 0;
    while (!text.empty()) {
        size_t split = text.find(L'+');
        auto part = trim(text.substr(0, split));
        if (equal(part, L"Ctrl") || equal(part, L"Control")) mods |= MOD_CONTROL;
        else if (equal(part, L"Alt")) mods |= MOD_ALT;
        else if (equal(part, L"Shift")) mods |= MOD_SHIFT;
        else if (equal(part, L"Win")) mods |= MOD_WIN;
        else if (!part.empty() && !(key = parse_key(part))) return;
        if (split == text.npos) break;
        text.remove_prefix(split + 1);
    }
    if (key && (mods || (key >= VK_F1 && key <= VK_F24)) && key != VK_CONTROL
        && key != VK_MENU && key != VK_SHIFT && key != VK_LWIN && key != VK_RWIN
        && !(key >= VK_LSHIFT && key <= VK_RMENU)) {
        settings.modifiers = mods;
        settings.key = key;
    }
}

uint64_t created(HANDLE process) {
    FILETIME start{}, end{}, kernel{}, user{};
    if (!GetProcessTimes(process, &start, &end, &kernel, &user)) return 0;
    return (static_cast<uint64_t>(start.dwHighDateTime) << 32) | start.dwLowDateTime;
}

uint64_t created(DWORD pid) {
    Handle process{OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid)};
    return process ? created(process.value) : 0;
}

const Process* find(const std::vector<Process>& processes, DWORD id) {
    auto it = std::find_if(processes.begin(), processes.end(), [id](const Process& p) { return p.id == id; });
    return it == processes.end() ? nullptr : &*it;
}

int order(std::wstring_view a, std::wstring_view b) {
    if (a.empty() || b.empty()) return a.empty() ? (b.empty() ? 0 : -1) : 1;
    return CompareStringOrdinal(a.data(), static_cast<int>(a.size()), b.data(), static_cast<int>(b.size()), TRUE) - CSTR_EQUAL;
}

struct WindowSearch { DWORD id; HWND found = nullptr; };
BOOL CALLBACK find_window(HWND window, LPARAM context) {
    auto& search = *reinterpret_cast<WindowSearch*>(context);
    DWORD pid = 0;
    GetWindowThreadProcessId(window, &pid);
    if (pid != search.id || !IsWindowVisible(window) || GetWindow(window, GW_OWNER)) return TRUE;
    DWORD cloaked = 0;
    if (SUCCEEDED(DwmGetWindowAttribute(window, DWMWA_CLOAKED, &cloaked, sizeof(cloaked))) && cloaked) return TRUE;
    search.found = window;
    return FALSE;
}

Target process_data(DWORD pid, const std::vector<Process>& processes) {
    Target result;
    result.id = pid;
    if (const auto* record = find(processes, pid)) result.name = record->name;
    Handle process{OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid)};
    if (!process) return result;
    result.created = created(process.value);
    wchar_t buffer[MAX_PATH];
    DWORD size = ARRAYSIZE(buffer);
    if (QueryFullProcessImageNameW(process.value, 0, buffer, &size)) result.path.assign(buffer, size);
    else if (GetLastError() == ERROR_INSUFFICIENT_BUFFER) {
        std::wstring long_path(32768, L'\0');
        size = static_cast<DWORD>(long_path.size());
        if (QueryFullProcessImageNameW(process.value, 0, long_path.data(), &size)) result.path.assign(long_path.data(), size);
    }
    if (!result.path.empty()) result.name = basename(result.path);
    return result;
}
}

bool equal(std::wstring_view left, std::wstring_view right) { return order(left, right) == 0; }

std::wstring_view basename(std::wstring_view path) {
    auto pos = path.find_last_of(L"\\/");
    return pos == path.npos ? path : path.substr(pos + 1);
}

std::wstring directory(std::wstring_view path) {
    auto pos = path.find_last_of(L"\\/");
    return pos == path.npos ? std::wstring{} : std::wstring(path.substr(0, pos == 2 && path[1] == L':' ? 3 : pos));
}

std::wstring executable_path() {
    std::wstring path(32768, L'\0');
    DWORD n = GetModuleFileNameW(nullptr, path.data(), static_cast<DWORD>(path.size()));
    if (!n || n >= path.size()) return {};
    path.resize(n);
    return path;
}

std::wstring hotkey_text(UINT mods, UINT key) {
    std::wstring result;
    if (mods & MOD_CONTROL) result += L"Ctrl + ";
    if (mods & MOD_ALT) result += L"Alt + ";
    if (mods & MOD_SHIFT) result += L"Shift + ";
    if (mods & MOD_WIN) result += L"Win + ";
    if (key >= 'A' && key <= 'Z') return result + static_cast<wchar_t>(key);
    if (key >= '0' && key <= '9') return result + L"D" + static_cast<wchar_t>(key);
    if (key >= VK_F1 && key <= VK_F24) return result + L"F" + std::to_wstring(key - VK_F1 + 1);
    if (key >= VK_NUMPAD0 && key <= VK_NUMPAD9) return result + L"NumPad" + std::to_wstring(key - VK_NUMPAD0);
    for (auto entry : key_names) if (entry.key == key) return result + entry.name;
    return result + std::to_wstring(key);
}

Settings load_settings(const std::wstring& path) {
    Settings s;
    Handle file{CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, 0, nullptr)};
    if (!file) return s;
    DWORD size = GetFileSize(file.value, nullptr), actual = 0;
    if (size > 32768) return s;
    std::string bytes(size, '\0');
    if (!ReadFile(file.value, bytes.data(), size, &actual, nullptr)) return s;
    int wide_size = MultiByteToWideChar(CP_UTF8, 0, bytes.data(), actual, nullptr, 0);
    std::wstring text(wide_size, L'\0');
    if (wide_size) MultiByteToWideChar(CP_UTF8, 0, bytes.data(), actual, text.data(), wide_size);
    std::wstring_view lines(text);
    if (!lines.empty() && lines.front() == L'\ufeff') lines.remove_prefix(1);
    bool x = false, y = false, width = false, height = false;
    int version = 0;
    while (!lines.empty()) {
        size_t end = lines.find(L'\n');
        auto line = lines.substr(0, end);
        lines.remove_prefix(end == lines.npos ? lines.size() : end + 1);
        size_t separator = line.find(L'=');
        if (separator == line.npos) continue;
        auto name = trim(line.substr(0, separator)), value = trim(line.substr(separator + 1));
        int n;
        auto flag = [&](bool& out) {
            if (value == L"1" || equal(value, L"true")) out = true;
            if (value == L"0" || equal(value, L"false")) out = false;
        };
        if (equal(name, L"hotkey")) parse_hotkey(value, s);
        else if (equal(name, L"theme")) s.dark = equal(value, L"dark");
        else if (equal(name, L"topmost")) flag(s.topmost);
        else if (equal(name, L"kill_tree")) flag(s.tree);
        else if (equal(name, L"taskbar_mid_close")) flag(s.middle);
        else if (equal(name, L"autostart")) flag(s.autostart);
        else if (equal(name, L"window_x") && number(value, n)) { s.placement.left = n; x = true; }
        else if (equal(name, L"window_y") && number(value, n)) { s.placement.top = n; y = true; }
        else if (equal(name, L"window_w") && number(value, n)) { s.placement.right = n; width = n > 0; }
        else if (equal(name, L"window_h") && number(value, n)) { s.placement.bottom = n; height = n > 0; }
        else if (equal(name, L"layout_version")) number(value, version);
    }
    s.has_position = x && y;
    s.has_size = width && height && version >= 5;
    return s;
}

bool save_settings(const std::wstring& path, const Settings& s) {
    auto text = L"layout_version=5\r\ntheme=" + std::wstring(s.dark ? L"dark" : L"light")
        + L"\r\nhotkey=" + hotkey_text(s.modifiers, s.key) + L"\r\ntopmost=" + (s.topmost ? L"1" : L"0")
        + L"\r\nkill_tree=" + (s.tree ? L"1" : L"0") + L"\r\ntaskbar_mid_close=" + (s.middle ? L"1" : L"0")
        + L"\r\nautostart=" + (s.autostart ? L"1" : L"0") + L"\r\nmaximized=0\r\n";
    if (s.has_position) text += L"window_x=" + std::to_wstring(s.placement.left) + L"\r\nwindow_y=" + std::to_wstring(s.placement.top) + L"\r\n";
    if (s.has_size) text += L"window_w=" + std::to_wstring(s.placement.right) + L"\r\nwindow_h=" + std::to_wstring(s.placement.bottom) + L"\r\n";
    int size = WideCharToMultiByte(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), nullptr, 0, nullptr, nullptr);
    std::string bytes(size, '\0');
    if (size) WideCharToMultiByte(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), bytes.data(), size, nullptr, nullptr);
    auto temporary = path + L"." + std::to_wstring(GetCurrentProcessId()) + L".tmp";
    bool written = false;
    {
        Handle file{CreateFileW(temporary.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, 0, nullptr)};
        DWORD actual = 0;
        written = file && WriteFile(file.value, bytes.data(), size, &actual, nullptr) && actual == static_cast<DWORD>(size);
    }
    if (written && MoveFileExW(temporary.c_str(), path.c_str(), MOVEFILE_REPLACE_EXISTING)) return true;
    DeleteFileW(temporary.c_str());
    return false;
}

bool set_autostart(bool enabled, const std::wstring& exe_path) {
    constexpr wchar_t run_key[] = L"Software\\Microsoft\\Windows\\CurrentVersion\\Run";
    constexpr wchar_t run_name[] = L"TaskKiller";
    HKEY key = nullptr;
    if (!enabled) {
        LSTATUS status = RegOpenKeyExW(HKEY_CURRENT_USER, run_key, 0, KEY_SET_VALUE, &key);
        if (status == ERROR_FILE_NOT_FOUND) return true;
        if (status != ERROR_SUCCESS) return false;
        LSTATUS deleted = RegDeleteValueW(key, run_name);
        RegCloseKey(key);
        return deleted == ERROR_SUCCESS || deleted == ERROR_FILE_NOT_FOUND;
    }
    if (exe_path.empty()) return false;
    if (RegCreateKeyExW(HKEY_CURRENT_USER, run_key, 0, nullptr, 0, KEY_SET_VALUE, nullptr, &key, nullptr) != ERROR_SUCCESS)
        return false;
    std::wstring command = L"\"" + exe_path + L"\"";
    DWORD bytes = static_cast<DWORD>((command.size() + 1) * sizeof(wchar_t));
    LSTATUS saved = RegSetValueExW(key, run_name, 0, REG_SZ, reinterpret_cast<const BYTE*>(command.c_str()), bytes);
    RegCloseKey(key);
    return saved == ERROR_SUCCESS;
}

std::vector<Process> snapshot() {
    std::vector<Process> result;
    Handle snap{CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0)};
    PROCESSENTRY32W item{};
    item.dwSize = sizeof(item);
    if (snap && Process32FirstW(snap.value, &item)) {
        do {
            if (item.th32ProcessID && item.szExeFile[0]) result.push_back({item.th32ProcessID, item.th32ParentProcessID, item.szExeFile});
        } while (Process32NextW(snap.value, &item));
    }
    return result;
}

std::vector<Group> search(const std::vector<Process>& processes, std::wstring_view text) {
    text = trim(text);
    std::vector<const Process*> hits;
    for (const auto& p : processes) {
        if (p.id == GetCurrentProcessId()) continue;
        if (text.empty() || FindStringOrdinal(FIND_FROMSTART, p.name.data(), static_cast<int>(p.name.size()),
            text.data(), static_cast<int>(text.size()), TRUE) >= 0) hits.push_back(&p);
    }
    auto rank = [&](std::wstring_view name) {
        if (text.empty() || equal(text, name)) return 0;
        return equal(name.substr(0, text.size()), text) ? 1 : 2;
    };
    std::stable_sort(hits.begin(), hits.end(), [&](const Process* a, const Process* b) {
        int ra = rank(a->name), rb = rank(b->name);
        return ra == rb ? order(a->name, b->name) < 0 : ra < rb;
    });
    std::vector<Group> groups;
    for (auto* p : hits) {
        if (groups.empty() || !equal(groups.back().name, p->name)) groups.push_back({p->name, {}});
        groups.back().ids.push_back(p->id);
    }
    return groups;
}

Target inspect(DWORD pid, HWND window, const std::vector<Process>& processes) {
    if (!window && pid) {
        WindowSearch search{pid};
        EnumWindows(find_window, reinterpret_cast<LPARAM>(&search));
        window = search.found;
    }
    if (!pid && window) GetWindowThreadProcessId(window, &pid);
    auto result = process_data(pid, processes);
    result.window = window;
    if (window) {
        wchar_t title[512]{}, cls[256]{};
        GetWindowTextW(window, title, ARRAYSIZE(title));
        GetClassNameW(window, cls, ARRAYSIZE(cls));
        result.title = title;
        result.window_class = cls;
        if (FAILED(DwmGetWindowAttribute(window, DWMWA_EXTENDED_FRAME_BOUNDS, &result.bounds, sizeof(result.bounds))))
            GetWindowRect(window, &result.bounds);
    }
    return result;
}

std::vector<Target> ancestry(const Target& target, const std::vector<Process>& processes) {
    std::vector<Target> chain;
    if (!target.id) return chain;
    chain.push_back(target);
    auto entry = find(processes, target.id);
    while (entry && chain.size() < 32) {
        entry = find(processes, entry->parent);
        if (!entry || std::any_of(chain.begin(), chain.end(), [&](const Target& item) { return item.id == entry->id; })) break;
        auto parent = process_data(entry->id, processes);
        if (chain.back().created && parent.created > chain.back().created) break;
        chain.push_back(std::move(parent));
    }
    std::reverse(chain.begin(), chain.end());
    return chain;
}

size_t main_process(const std::vector<Target>& chain) {
    constexpr std::wstring_view hosts[]{L"System", L"Registry", L"Idle", L"smss.exe", L"csrss.exe", L"wininit.exe",
        L"services.exe", L"lsass.exe", L"winlogon.exe", L"userinit.exe", L"svchost.exe", L"explorer.exe",
        L"sihost.exe", L"taskhostw.exe", L"RuntimeBroker.exe", L"dllhost.exe", L"conhost.exe",
        L"ApplicationFrameHost.exe", L"WmiPrvSE.exe"};
    for (size_t i = 0; i < chain.size(); ++i) {
        if (std::none_of(std::begin(hosts), std::end(hosts), [&](std::wstring_view host) { return equal(chain[i].name, host); })) return i;
    }
    return chain.empty() ? 0 : chain.size() - 1;
}

std::vector<Identity> plan_kill(const Target& target, KillMode mode, bool tree, const std::vector<Process>& processes) {
    std::vector<Identity> roots;
    if (!target.id || !target.created || created(target.id) != target.created) return roots;
    if (mode == KillMode::same_name) {
        for (const auto& p : processes) {
            if (p.id != GetCurrentProcessId() && equal(p.name, target.name)) roots.push_back({p.id, created(p.id)});
        }
    } else roots.push_back({target.id, target.created});

    if (!tree && mode != KillMode::children) return roots;

    std::unordered_set<DWORD> seen;
    for (const auto& root : roots) seen.insert(root.id);
    std::vector<Identity> plan = roots;
    for (size_t i = 0; i < plan.size(); ++i) {
        auto parent = plan[i];
        if (!parent.created) continue;
        for (const auto& child : processes) {
            if (child.parent != parent.id || child.id == GetCurrentProcessId() || seen.count(child.id)) continue;
            auto start = created(child.id);
            if (!start || start < parent.created) continue;
            seen.insert(child.id);
            plan.push_back({child.id, start});
        }
    }
    if (mode == KillMode::children) plan.erase(plan.begin(), plan.begin() + roots.size());
    std::reverse(plan.begin(), plan.end());
    return plan;
}

unsigned execute_kill(const std::vector<Identity>& targets, std::wstring& error) {
    unsigned done = 0;
    for (const auto& target : targets) {
        if (!target.id || target.id == GetCurrentProcessId() || !target.created) {
            if (error.empty()) error = L"无法核验目标进程，请以管理员身份运行或重新选择。";
            continue;
        }
        Handle process{OpenProcess(PROCESS_TERMINATE | PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE, FALSE, target.id)};
        if (!process) {
            DWORD failure = GetLastError();
            if (error.empty()) error = failure == ERROR_ACCESS_DENIED ? L"权限不足，请以管理员身份运行本工具。"
                : L"无法打开目标进程（Win32 " + std::to_wstring(failure) + L"）。";
            continue;
        }
        if (created(process.value) != target.created) {
            if (error.empty()) error = L"目标进程已变化，请重新选择。";
            continue;
        }
        if (TerminateProcess(process.value, 1)) {
            ++done;
            WaitForSingleObject(process.value, 80);
        } else if (error.empty()) error = L"结束进程失败（Win32 " + std::to_wstring(GetLastError()) + L"）。";
    }
    return done;
}

bool self_test() {
    std::vector<Process> items{{101,0,L"preapp.exe"}, {102,0,L"app.exe"}, {103,0,L"APP.EXE"}, {104,0,L"app-extra.exe"}};
    auto groups = search(items, L" app.exe ");
    if (groups.size() != 2 || groups[0].ids.size() != 2 || groups[0].ids[0] != 102) return false;
    groups = search(items, L"app");
    if (groups.size() != 3 || !equal(groups[0].name, L"app-extra.exe") || groups[1].ids.size() != 2) return false;
    Settings config;
    if (config.autostart) return false;
    parse_hotkey(L"Ctrl + Shift + F11", config);
    if (hotkey_text(config.modifiers, config.key) != L"Ctrl + Shift + F11") return false;
    auto ini_test = directory(executable_path()) + L"\\taskkiller-selftest-" + std::to_wstring(GetCurrentProcessId()) + L".ini";
    config.autostart = true;
    bool ini_ok = save_settings(ini_test, config) && load_settings(ini_test).autostart;
    DeleteFileW(ini_test.c_str());
    if (!ini_ok) return false;
    auto live = snapshot();
    auto own = inspect(GetCurrentProcessId(), nullptr, live);
    return own.created && equal(own.path, executable_path()) && !ancestry(own, live).empty() && taskbar::self_test();
}
}
