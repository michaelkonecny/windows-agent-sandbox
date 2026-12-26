// with-hooks launcher (specs/workarounds/claude-voice/spec.md): starts a program with the x64 workaround-hooks DLL
// loaded (Detours DetourCreateProcessWithDllsW), waits for it and exits with its exit code.
//
// Usage: with-hooks.exe <program> [arguments...]
// - No folder in <program>: found on PATH, ".exe" appended when it has no extension. With a folder: as given, or with
//   ".exe" appended when that file is missing and the name has no extension. Not found: exit code 127.
// - Not an .exe (.cmd, .bat, ...): started as-is, without the DLL.
// - Start fails: exit code 126.
// Console inherited; Ctrl+C and Ctrl+Break are left to the child — a handler, not SetConsoleCtrlHandler(NULL, TRUE),
// whose "ignore" flag children would inherit.

#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#include <detours.h>

#include "command_line.h"

#include <cstdio>
#include <string>
#include <vector>

namespace {

constexpr int NotFound = 127;
constexpr int CannotStart = 126;

BOOL WINAPI LeaveToChild(DWORD type) { return type == CTRL_C_EVENT || type == CTRL_BREAK_EVENT; }

bool HasFolder(const std::wstring& program) { return program.find_first_of(L"\\/:") != std::wstring::npos; }

std::wstring Resolve(const std::wstring& program)
{
    std::vector<wchar_t> buffer(32768);
    if (HasFolder(program))
    {
        DWORD n = GetFullPathNameW(program.c_str(), static_cast<DWORD>(buffer.size()), buffer.data(), nullptr);
        if (n == 0 || n >= buffer.size()) return L"";
        auto isFile = [](const std::wstring& p) {
            DWORD attributes = GetFileAttributesW(p.c_str());
            return attributes != INVALID_FILE_ATTRIBUTES && !(attributes & FILE_ATTRIBUTE_DIRECTORY);
        };
        const std::wstring full(buffer.data());
        if (isFile(full)) return full;
        // git-bash's `type -p claude` names claude.exe without its extension.
        const size_t name = full.find_last_of(L'\\') + 1;
        if (full.find(L'.', name) == std::wstring::npos && isFile(full + L".exe")) return full + L".exe";
        return L"";
    }
    std::vector<wchar_t> path(32768);
    DWORD p = GetEnvironmentVariableW(L"PATH", path.data(), static_cast<DWORD>(path.size()));
    if (p == 0 || p >= path.size()) return L"";
    DWORD n = SearchPathW(path.data(), program.c_str(), L".exe", static_cast<DWORD>(buffer.size()), buffer.data(), nullptr);
    return n == 0 || n >= buffer.size() ? L"" : std::wstring(buffer.data());
}

bool IsExe(const std::wstring& path)
{
    return path.size() >= 4 && _wcsicmp(path.c_str() + path.size() - 4, L".exe") == 0;
}

// The DLL beside this exe, as the ANSI path Detours wants; the 8.3 short path when the long one doesn't fit the code page.
std::string HooksDll()
{
    wchar_t self[MAX_PATH];
    DWORD n = GetModuleFileNameW(nullptr, self, MAX_PATH);
    if (n == 0 || n >= MAX_PATH) return "";
    std::wstring dll(self);
    dll = dll.substr(0, dll.find_last_of(L'\\') + 1) + L"workaround-hooks.dll";
    auto toAnsi = [](const std::wstring& w, bool& lossy) {
        // A UTF-8 ANSI code page (a Windows option) holds every path, and rejects the lossiness flags.
        const bool utf8 = GetACP() == CP_UTF8;
        const DWORD flags = utf8 ? 0 : WC_NO_BEST_FIT_CHARS;
        BOOL usedDefault = FALSE;
        BOOL* usedDefaultOut = utf8 ? nullptr : &usedDefault;
        int bytes = WideCharToMultiByte(CP_ACP, flags, w.c_str(), -1, nullptr, 0, nullptr, usedDefaultOut);
        std::string a(bytes > 0 ? bytes - 1 : 0, '\0');
        if (bytes > 0) WideCharToMultiByte(CP_ACP, flags, w.c_str(), -1, a.data(), bytes, nullptr, usedDefaultOut);
        lossy = bytes == 0 || usedDefault;
        return a;
    };
    bool lossy = false;
    std::string ansi = toAnsi(dll, lossy);
    if (!lossy) return ansi;
    wchar_t shortPath[MAX_PATH];
    DWORD s = GetShortPathNameW(dll.c_str(), shortPath, MAX_PATH);
    if (s == 0 || s >= MAX_PATH) return "";
    ansi = toAnsi(shortPath, lossy);
    return lossy ? "" : ansi;
}

std::wstring Message(DWORD error)
{
    wchar_t* text = nullptr;
    FormatMessageW(FORMAT_MESSAGE_ALLOCATE_BUFFER | FORMAT_MESSAGE_FROM_SYSTEM | FORMAT_MESSAGE_IGNORE_INSERTS, nullptr, error, 0,
                   reinterpret_cast<LPWSTR>(&text), 0, nullptr);
    std::wstring message = text ? text : L"error " + std::to_wstring(error);
    LocalFree(text);
    while (!message.empty() && (message.back() == L'\n' || message.back() == L'\r' || message.back() == L' ')) message.pop_back();
    return message;
}

}  // namespace

int wmain(int argc, wchar_t** argv)
{
    if (argc < 2)
    {
        std::fwprintf(stderr, L"usage: with-hooks <program> [arguments...]\n");
        return CannotStart;
    }
    const std::wstring program = argv[1];
    const std::wstring path = Resolve(program);
    if (path.empty())
    {
        std::fwprintf(stderr, L"with-hooks: %ls: not found\n", program.c_str());
        return NotFound;
    }

    std::wstring commandLine = workaround_hooks::QuoteArgument(path);
    for (int i = 2; i < argc; ++i) commandLine += L" " + workaround_hooks::QuoteArgument(argv[i]);

    SetConsoleCtrlHandler(LeaveToChild, TRUE);
    STARTUPINFOW startup{};
    startup.cb = sizeof startup;
    PROCESS_INFORMATION info{};
    BOOL started;
    if (IsExe(path))
    {
        const std::string dll = HooksDll();
        if (dll.empty())
        {
            std::fwprintf(stderr, L"with-hooks: %ls: workaround-hooks.dll not found beside the launcher\n", program.c_str());
            return CannotStart;
        }
        LPCSTR dlls[] = {dll.c_str()};
        started = DetourCreateProcessWithDllsW(path.c_str(), commandLine.data(), nullptr, nullptr, FALSE, 0, nullptr, nullptr,
                                               &startup, &info, 1, dlls, nullptr);
    }
    else
    {
        started = CreateProcessW(nullptr, commandLine.data(), nullptr, nullptr, FALSE, 0, nullptr, nullptr, &startup, &info);
    }
    if (!started)
    {
        std::fwprintf(stderr, L"with-hooks: %ls: %ls\n", program.c_str(), Message(GetLastError()).c_str());
        return CannotStart;
    }
    CloseHandle(info.hThread);
    WaitForSingleObject(info.hProcess, INFINITE);
    DWORD exitCode = 0;
    GetExitCodeProcess(info.hProcess, &exitCode);
    CloseHandle(info.hProcess);
    return static_cast<int>(exitCode);
}
