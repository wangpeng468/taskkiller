#include "NativeHandoff.h"
#include <string_view>
#include <utility>
#include <vector>

namespace native_handoff {
namespace {
constexpr BYTE ready_byte = 1;
constexpr DWORD startup_timeout = 6000;

struct Handle {
    HANDLE value = nullptr;
    ~Handle() { reset(); }
    void reset() {
        if (value && value != INVALID_HANDLE_VALUE) CloseHandle(value);
        value = nullptr;
    }
};

bool read_bytes(HANDLE pipe, void* data, DWORD size) {
    auto ptr = static_cast<BYTE*>(data);
    while (size) {
        DWORD actual = 0;
        if (!ReadFile(pipe, ptr, size, &actual, nullptr) || !actual) return false;
        ptr += actual;
        size -= actual;
    }
    return true;
}

bool write_bytes(HANDLE pipe, const void* data, DWORD size) {
    auto ptr = static_cast<const BYTE*>(data);
    while (size) {
        DWORD actual = 0;
        if (!WriteFile(pipe, ptr, size, &actual, nullptr) || !actual) return false;
        ptr += actual;
        size -= actual;
    }
    return true;
}

// Match the earlier BinaryReader/BinaryWriter format so old and new tray builds can hand off.
bool read_text(HANDLE pipe, std::string& text) {
    DWORD size = 0;
    for (int shift = 0; shift <= 21; shift += 7) {
        BYTE next;
        if (!read_bytes(pipe, &next, sizeof(next))) return false;
        size |= static_cast<DWORD>(next & 0x7f) << shift;
        if (next & 0x80) continue;
        if (size > 1024 * 1024) return false;
        text.resize(size);
        return read_bytes(pipe, text.data(), size);
    }
    return false;
}

bool write_text(HANDLE pipe, const std::string& text) {
    DWORD remaining = static_cast<DWORD>(text.size());
    while (remaining >= 128) {
        BYTE next = static_cast<BYTE>(remaining | 0x80);
        if (!write_bytes(pipe, &next, sizeof(next))) return false;
        remaining >>= 7;
    }
    BYTE end = static_cast<BYTE>(remaining);
    return write_bytes(pipe, &end, sizeof(end)) && write_bytes(pipe, text.data(), static_cast<DWORD>(text.size()));
}

bool write_session(HANDLE pipe, const Session& s) {
    return write_text(pipe, s.search) && write_text(pipe, s.locked_name)
        && write_bytes(pipe, &s.pid, sizeof(s.pid)) && write_bytes(pipe, &s.process_created, sizeof(s.process_created))
        && write_bytes(pipe, &s.window, sizeof(s.window)) && write_text(pipe, s.status) && write_bytes(pipe, &s.tone, sizeof(s.tone))
        && write_bytes(pipe, &s.modifiers, sizeof(s.modifiers)) && write_bytes(pipe, &s.key, sizeof(s.key))
        && write_text(pipe, s.hotkey_display) && write_bytes(pipe, &s.middle_click, sizeof(s.middle_click));
}

bool lock_mutex(HANDLE mutex, DWORD timeout) {
    DWORD result = WaitForSingleObject(mutex, timeout);
    return result == WAIT_OBJECT_0 || result == WAIT_ABANDONED;
}

struct Replacement {
    const wchar_t* property;
    UINT message;
    Handle process;
};

BOOL CALLBACK request_replacement(HWND window, LPARAM data) {
    auto& request = *reinterpret_cast<Replacement*>(data);
    if (!GetPropW(window, request.property)) return TRUE;
    DWORD pid = 0;
    GetWindowThreadProcessId(window, &pid);
    request.process.value = OpenProcess(SYNCHRONIZE, FALSE, pid);
    PostMessageW(window, request.message, 0, 0);
    return FALSE;
}
}

Instance::~Instance() {
    // Let a waiting process acquire ownership when this thread exits.
    if (owner_) CloseHandle(owner_);
    if (startup_) CloseHandle(startup_);
}

bool Instance::begin(std::wstring executable, bool transferred) {
    CharLowerBuffW(executable.data(), static_cast<DWORD>(executable.size()));
    uint64_t hash = 14695981039346656037ull;
    for (wchar_t ch : executable) hash = (hash ^ ch) * 1099511628211ull;
    name_ = L"XTaskKiller.Instance." + std::to_wstring(hash);
    replacement_ = RegisterWindowMessageW(name_.c_str());
    if (!replacement_) return false;

    auto gate = L"Local\\" + name_ + L".Startup";
    startup_ = CreateMutexExW(nullptr, gate.c_str(), 0, SYNCHRONIZE);
    // Let an external launch take priority over a handoff that has yet to begin.
    if (!startup_ || !lock_mutex(startup_, transferred ? 0 : startup_timeout)) return false;
    if (transferred) return true;

    Replacement request{name_.c_str(), replacement_, {}};
    EnumWindows(request_replacement, reinterpret_cast<LPARAM>(&request));
    return !request.process.value || WaitForSingleObject(request.process.value, startup_timeout) == WAIT_OBJECT_0;
}

bool Instance::acquire() {
    auto owner = L"Local\\" + name_ + L".Owner";
    owner_ = CreateMutexExW(nullptr, owner.c_str(), 0, SYNCHRONIZE);
    return owner_ && lock_mutex(owner_, startup_timeout);
}

bool Instance::ready(HWND window) {
    ChangeWindowMessageFilterEx(window, replacement_, MSGFLT_ALLOW, nullptr);
    if (!SetPropW(window, name_.c_str(), reinterpret_cast<HANDLE>(1))) return false;
    if (!ReleaseMutex(startup_)) return false;
    CloseHandle(startup_);
    startup_ = nullptr;
    return true;
}

std::wstring utf16(const std::string& text) {
    int length = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, text.data(), static_cast<int>(text.size()), nullptr, 0);
    std::wstring result(length, L'\0');
    if (length) MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, text.data(), static_cast<int>(text.size()), result.data(), length);
    return result;
}

std::string utf8(const std::wstring& text) {
    int length = WideCharToMultiByte(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), nullptr, 0, nullptr, nullptr);
    std::string result(length, '\0');
    if (length) WideCharToMultiByte(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), result.data(), length, nullptr, nullptr);
    return result;
}

bool receive(Session& s) {
    HANDLE input = GetStdHandle(STD_INPUT_HANDLE), output = GetStdHandle(STD_OUTPUT_HANDLE);
    if (GetFileType(input) != FILE_TYPE_PIPE || GetFileType(output) != FILE_TYPE_PIPE) return false;
    BYTE commit = 0;
    bool accepted = write_bytes(output, &ready_byte, sizeof(ready_byte))
        && read_text(input, s.search) && read_text(input, s.locked_name)
        && read_bytes(input, &s.pid, sizeof(s.pid)) && read_bytes(input, &s.process_created, sizeof(s.process_created))
        && read_bytes(input, &s.window, sizeof(s.window)) && read_text(input, s.status) && read_bytes(input, &s.tone, sizeof(s.tone))
        && read_bytes(input, &s.modifiers, sizeof(s.modifiers)) && read_bytes(input, &s.key, sizeof(s.key))
        && read_text(input, s.hotkey_display) && read_bytes(input, &s.middle_click, sizeof(s.middle_click))
        && read_bytes(input, &commit, sizeof(commit)) && commit == ready_byte;
    CloseHandle(input);
    CloseHandle(output);
    return accepted;
}

struct Handoff::Prepared {
    Handle process;
    Handle input;
    DWORD pid = 0;
};

Handoff::Handoff() = default;

Handoff::~Handoff() {
    shutting_down_ = true;
    if (thread_) {
        WaitForSingleObject(thread_, INFINITE);
        CloseHandle(thread_);
    }
}

bool Handoff::begin(HWND window, UINT message, std::wstring path, std::wstring arguments) {
    if (thread_) return false;
    window_ = window;
    message_ = message;
    path_ = std::move(path);
    arguments_ = std::move(arguments);
    thread_ = CreateThread(nullptr, 0, worker, this, 0, nullptr);
    return thread_ != nullptr;
}

DWORD WINAPI Handoff::worker(void* context) {
    auto& handoff = *static_cast<Handoff*>(context);
    auto ready = handoff.prepare();
    std::lock_guard lock(handoff.mutex_);
    if (!handoff.shutting_down_ && PostMessageW(handoff.window_, handoff.message_, 0, 0)) handoff.result_ = std::move(ready);
    return 0;
}

std::unique_ptr<Handoff::Prepared> Handoff::prepare() {
    auto next = std::make_unique<Prepared>();
    Handle child_input, child_output, output;
    SECURITY_ATTRIBUTES inherit{sizeof(inherit), nullptr, TRUE};
    if (!CreatePipe(&child_input.value, &next->input.value, &inherit, 0)
        || !CreatePipe(&output.value, &child_output.value, &inherit, 0)
        || !SetHandleInformation(next->input.value, HANDLE_FLAG_INHERIT, 0)
        || !SetHandleInformation(output.value, HANDLE_FLAG_INHERIT, 0)) return {};

    STARTUPINFOEXW start{};
    start.StartupInfo.cb = sizeof(start);
    start.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
    start.StartupInfo.hStdInput = child_input.value;
    start.StartupInfo.hStdOutput = start.StartupInfo.hStdError = child_output.value;
    SIZE_T bytes = 0;
    InitializeProcThreadAttributeList(nullptr, 1, 0, &bytes);
    std::vector<BYTE> attributes(bytes);
    start.lpAttributeList = reinterpret_cast<LPPROC_THREAD_ATTRIBUTE_LIST>(attributes.data());
    if (!InitializeProcThreadAttributeList(start.lpAttributeList, 1, 0, &bytes)) return {};
    HANDLE inherited[]{child_input.value, child_output.value};
    BOOL allowed = UpdateProcThreadAttribute(start.lpAttributeList, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST,
        inherited, sizeof(inherited), nullptr, nullptr);
    std::wstring command = L"\"" + path_ + L"\" " + arguments_;
    PROCESS_INFORMATION child{};
    BOOL started = allowed && CreateProcessW(path_.c_str(), command.data(),
        nullptr, nullptr, TRUE, EXTENDED_STARTUPINFO_PRESENT, nullptr, nullptr, &start.StartupInfo, &child);
    DeleteProcThreadAttributeList(start.lpAttributeList);
    if (!started) return {};
    child_input.reset();
    child_output.reset();
    CloseHandle(child.hThread);
    next->process.value = child.hProcess;
    next->pid = child.dwProcessId;
    DWORD tick = GetTickCount();
    while (!shutting_down_ && GetTickCount() - tick < 4000) {
        DWORD available = 0;
        if (!PeekNamedPipe(output.value, nullptr, 0, nullptr, &available, nullptr)) break;
        if (available) {
            BYTE ready;
            if (read_bytes(output.value, &ready, sizeof(ready)) && ready == ready_byte) return next;
            break;
        }
        if (WaitForSingleObject(next->process.value, 20) != WAIT_TIMEOUT) break;
    }
    return {};
}

bool Handoff::commit(const Session& session, bool foreground, void (*release)(), void (*recover)()) {
    std::unique_ptr<Prepared> next;
    {
        std::lock_guard lock(mutex_);
        next.swap(result_);
    }
    if (thread_) { CloseHandle(thread_); thread_ = nullptr; }
    if (!next || !write_session(next->input.value, session)) return false;
    if (foreground) AllowSetForegroundWindow(next->pid);
    release();
    if (write_bytes(next->input.value, &ready_byte, sizeof(ready_byte))) return true;
    recover();
    return false;
}

void Handoff::cancel_ready() {
    std::lock_guard lock(mutex_);
    result_.reset();
    if (thread_) { CloseHandle(thread_); thread_ = nullptr; }
}
}
