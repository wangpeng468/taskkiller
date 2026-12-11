#pragma once

#include <windows.h>
#include <atomic>
#include <cstdint>
#include <memory>
#include <mutex>
#include <string>

namespace native_handoff {
struct Session {
    std::string search, locked_name;
    uint32_t pid = 0;
    int64_t process_created = 0, window = 0;
    std::string status;
    int32_t tone = 0;
    uint32_t modifiers = 0, key = 0;
    std::string hotkey_display;
    BYTE middle_click = 0;
};

std::string utf8(const std::wstring& text);
std::wstring utf16(const std::string& text);
bool receive(Session& session);

class Instance {
public:
    Instance() = default;
    ~Instance();
    Instance(const Instance&) = delete;
    Instance& operator=(const Instance&) = delete;
    bool begin(std::wstring executable, bool transferred);
    bool acquire();
    bool ready(HWND window);
    bool replacement(UINT message) const { return replacement_ && message == replacement_; }

private:
    std::wstring name_;
    HANDLE startup_ = nullptr, owner_ = nullptr;
    UINT replacement_ = 0;
};

class Handoff {
public:
    Handoff();
    ~Handoff();
    Handoff(const Handoff&) = delete;
    Handoff& operator=(const Handoff&) = delete;
    bool begin(HWND window, UINT message, std::wstring path, std::wstring arguments);
    bool commit(const Session& session, bool foreground, void (*release)(), void (*recover)());
    void cancel_ready();
    bool waiting() const { return thread_ != nullptr; }

private:
    struct Prepared;
    static DWORD WINAPI worker(void* context);
    std::unique_ptr<Prepared> prepare();

    std::atomic<bool> shutting_down_{false};
    std::mutex mutex_;
    std::unique_ptr<Prepared> result_;
    HANDLE thread_ = nullptr;
    HWND window_ = nullptr;
    UINT message_ = 0;
    std::wstring path_, arguments_;
};
}
