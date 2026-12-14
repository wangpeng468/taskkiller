#pragma once

#include <windows.h>
#include <cstdint>
#include <string>
#include <string_view>
#include <vector>

namespace main_support {
struct Settings {
    UINT modifiers = MOD_CONTROL | MOD_ALT;
    UINT key = 'K';
    bool topmost = true, tree = false, dark = false, middle = true, autostart = false;
    RECT placement{};
    bool has_position = false, has_size = false;
};

std::wstring hotkey_text(UINT modifiers, UINT key);
Settings load_settings(const std::wstring& path);
bool save_settings(const std::wstring& path, const Settings& settings);
bool set_autostart(bool enabled, const std::wstring& exe_path);
std::wstring executable_path();

struct Process {
    DWORD id, parent;
    std::wstring name;
};

struct Group {
    std::wstring name;
    std::vector<DWORD> ids;
};

struct Target {
    DWORD id = 0;
    uint64_t created = 0;
    HWND window = nullptr;
    RECT bounds{};
    std::wstring name, title, window_class, path;
};

struct Identity {
    DWORD id;
    uint64_t created;
};

enum class KillMode { selected, children, same_name };

bool equal(std::wstring_view left, std::wstring_view right);
std::wstring_view basename(std::wstring_view path);
std::wstring directory(std::wstring_view path);
std::vector<Process> snapshot();
std::vector<Group> search(const std::vector<Process>& processes, std::wstring_view text);
Target inspect(DWORD pid, HWND window, const std::vector<Process>& processes);
std::vector<Target> ancestry(const Target& target, const std::vector<Process>& processes);
size_t main_process(const std::vector<Target>& chain);
std::vector<Identity> plan_kill(const Target& target, KillMode mode, bool tree, const std::vector<Process>& processes);
unsigned execute_kill(const std::vector<Identity>& targets, std::wstring& error);
bool self_test();
}
