// workaround-hooks DLL (specs/workarounds/workaround-hooks-dll-spec.md).
//
// Loaded into every .NET Framework process of a session as a CLR profiler (COR_ENABLE_PROFILING,
// COR_PROFILER, COR_PROFILER_PATH_32/_64), and with wait-named-pipe on into every modern .NET process as a CoreCLR
// profiler (CORECLR_ENABLE_PROFILING, CORECLR_PROFILER, CORECLR_PROFILER_PATH_32/_64). The profiler does nothing but
// install hooks, only in an AppContainer process, and only those SBX_WORKAROUND_HOOKS names (spec, Workarounds) —
// wait-named-pipe: the first two below; find-named-pipe: the third; vs-common-registry: the fourth; vs-unicode-output:
// the fifth. A modern .NET process gets wait-named-pipe's only (hook_list.h, InstalledIn).
// - kernelbase!WaitNamedPipeW: CreateNamedPipe / CreateFile put and find "\\.\pipe\X" in the container's
//   namespace, but WaitNamedPipe looks outside it and fails with ERROR_FILE_NOT_FOUND. "\\.\pipe\LOCAL\X"
//   names the same object and works with WaitNamedPipe, so the hook retries plain names with LOCAL\.
// - kernelbase!CreateNamedPipeW: a pipe created with an explicit DACL that grants only the user (MSBuild's node
//   pipes; modern .NET's PipeOptions.CurrentUserOnly, which Roslyn's BuildHost uses) can't be opened by an AppContainer
//   client, whose access check also needs its container SID. The hook adds a read/write allow entry for the process's
//   own container SID — same container only.
// - kernelbase!FindFirstFileW / FindFirstFileExW: the pipe file system lists a container's pipe as
//   "Sessions\<session>\AppContainerNamedObjects\<container SID>\X", so a search for "\\.\pipe\X" finds nothing
//   (ServiceHub's client polls Directory.GetFiles(@"\\.\pipe\", X) before connecting to its controller). A plain search
//   that finds nothing is retried with the process's own container path, each separator as '?'; a hit is returned
//   under the plain name.
// - kernelbase!RegOpenKeyExW: HKCU\Software\Microsoft lets AppContainers read the key itself, not its subkeys, so
//   opening VSCommon is denied; .NET Framework throws SecurityException and devenv's ConnectedUserPackage and the
//   ServiceHub identity service fail. A denied open of HKCU\Software\Microsoft\VSCommon or below returns
//   ERROR_FILE_NOT_FOUND — both callers treat a missing key as "nothing set". Grants nothing.
// - kernelbase!CreateProcessW: drops VS_UNICODE_OUTPUT from the child's environment. In Visual Studio builds
//   MSBuild's C++ tasks pass cl / link an output pipe handle there; link's restart for a full link leaves its child
//   with the variable but no usable handle. The container enforces strict handle checks, so the child's
//   GetFileType on it raises, link's exception filter prints through the same handle, recurses and crashes.
//   Without the variable the tools write to stdout, which MSBuild captures.
//
// Also loaded into one program by the launcher with-hooks.exe (Detours DetourCreateProcessWithDllsW) — sbx's claude
// with claude-voice on. Then DllMain, not the profiler, installs the hooks: claude-voice's only, on this path only.
// - kernelbase!SetThreadPriority: Claude Code's audio module passes its thread ID where a thread handle belongs. The
//   host returns ERROR_INVALID_HANDLE and recording goes on; under the container's strict handle checks the call
//   raises and claude.exe dies. A handle equal to the caller's thread ID gets FALSE / ERROR_INVALID_HANDLE without
//   calling Windows.
//
// kernel32's W functions are a jmp through kernel32's import of the kernelbase ones, and its A functions call
// through those same imports, so hooks on kernelbase cover every caller.
//
// Log: only with SBX_WORKAROUND_HOOKS_LOG=1, <GetTempPath>\sbx-workaround-hooks\<pid>.log (in an AppContainer: the container's
// AC\Temp): one line at start, one per rewritten wait that reached a pipe or failed otherwise, one per 1000
// waits that fell back (the .NET connect loop spins on a pipe that doesn't exist yet), one per patched DACL, one per
// pipe search found in the container, one per VSCommon open answered "not found", one per child started without VS_UNICODE_OUTPUT,
// one per SetThreadPriority refused.

#define WIN32_LEAN_AND_MEAN
#include <windows.h>

// corprof.h expects these from cor.h / corhdr.h (not in the Windows SDK); its own copy sits in an `#if 0`.
typedef LONG32 mdToken;
typedef mdToken mdModule;
typedef mdToken mdTypeDef;
typedef mdToken mdMethodDef;
typedef mdToken mdFieldDef;
typedef ULONG CorElementType;
typedef struct { DWORD dwOSPlatformId, dwOSMajorVersion, dwOSMinorVersion; } OSINFO;
typedef struct
{
    USHORT usMajorVersion, usMinorVersion, usBuildNumber, usRevisionNumber;
    LPWSTR szLocale;
    ULONG cbLocale;
    DWORD* rProcessor;
    ULONG ulProcessor;
    OSINFO* rOS;
    ULONG ulOS;
} ASSEMBLYMETADATA;

#include <corprof.h>
#include <detours.h>
#include <aclapi.h>
#include <sddl.h>

#include "env_block.h"
#include "hook_list.h"
#include "pipe_find.h"
#include "registry_key.h"
#include "thread_id_handle.h"

#include <atomic>
#include <cstdio>
#include <string>

namespace {

// {2D2CAFA2-B237-4218-85EB-8743A6EC34AE} — must match WorkaroundHooks.Clsid in Sbx.Engine.
constexpr CLSID ClsidWorkaroundHooks = {0x2d2cafa2, 0xb237, 0x4218, {0x85, 0xeb, 0x87, 0x43, 0xa6, 0xec, 0x34, 0xae}};

constexpr wchar_t PipePrefix[] = L"\\\\.\\pipe\\";
constexpr size_t PipePrefixLength = 9;
constexpr wchar_t LocalPrefix[] = L"LOCAL\\";
constexpr size_t LocalPrefixLength = 6;

using WaitNamedPipeWFn = BOOL(WINAPI*)(LPCWSTR, DWORD);
WaitNamedPipeWFn RealWaitNamedPipeW = nullptr;
using CreateNamedPipeWFn = HANDLE(WINAPI*)(LPCWSTR, DWORD, DWORD, DWORD, DWORD, DWORD, DWORD, LPSECURITY_ATTRIBUTES);
CreateNamedPipeWFn RealCreateNamedPipeW = nullptr;
using CreateProcessWFn = BOOL(WINAPI*)(LPCWSTR, LPWSTR, LPSECURITY_ATTRIBUTES, LPSECURITY_ATTRIBUTES, BOOL, DWORD, LPVOID,
                                       LPCWSTR, LPSTARTUPINFOW, LPPROCESS_INFORMATION);
CreateProcessWFn RealCreateProcessW = nullptr;
constexpr wchar_t UnicodeOutputVariable[] = L"VS_UNICODE_OUTPUT";
using FindFirstFileExWFn = HANDLE(WINAPI*)(LPCWSTR, FINDEX_INFO_LEVELS, LPVOID, FINDEX_SEARCH_OPS, LPVOID, DWORD);
FindFirstFileExWFn RealFindFirstFileExW = nullptr;
using FindFirstFileWFn = HANDLE(WINAPI*)(LPCWSTR, LPWIN32_FIND_DATAW);
FindFirstFileWFn RealFindFirstFileW = nullptr;
std::wstring containerSidString;  // set before the hooks are attached, read-only after
DWORD sessionId = 0;
std::atomic<long> foundPipes{0};
using RegOpenKeyExWFn = LSTATUS(WINAPI*)(HKEY, LPCWSTR, DWORD, REGSAM, PHKEY);
RegOpenKeyExWFn RealRegOpenKeyExW = nullptr;
constexpr wchar_t VsCommonKey[] = L"Software\\Microsoft\\VSCommon";
std::atomic<long> hiddenKeys{0};
using SetThreadPriorityFn = BOOL(WINAPI*)(HANDLE, int);
SetThreadPriorityFn RealSetThreadPriority = nullptr;
std::atomic<long> refusedPriorities{0};

BYTE containerSid[SECURITY_MAX_SID_SIZE];
bool haveContainerSid = false;
std::atomic<long> fallbacks{0};
std::atomic<long> patchedDacls{0};
std::atomic<long> strippedEnvironments{0};

HANDLE logFile = INVALID_HANDLE_VALUE;
SRWLOCK logLock = SRWLOCK_INIT;
std::atomic<long> rewritten{0};

void Log(const std::wstring& line)
{
    if (logFile == INVALID_HANDLE_VALUE) return;
    SYSTEMTIME t;
    GetLocalTime(&t);
    wchar_t stamp[32];
    swprintf_s(stamp, L"%02u:%02u:%02u.%03u ", t.wHour, t.wMinute, t.wSecond, t.wMilliseconds);
    std::wstring text = stamp + line + L"\r\n";
    int bytes = WideCharToMultiByte(CP_UTF8, 0, text.c_str(), static_cast<int>(text.size()), nullptr, 0, nullptr, nullptr);
    std::string utf8(bytes, '\0');
    WideCharToMultiByte(CP_UTF8, 0, text.c_str(), static_cast<int>(text.size()), utf8.data(), bytes, nullptr, nullptr);
    AcquireSRWLockExclusive(&logLock);
    DWORD written;
    WriteFile(logFile, utf8.data(), static_cast<DWORD>(utf8.size()), &written, nullptr);
    ReleaseSRWLockExclusive(&logLock);
}

void OpenLog()
{
    wchar_t flag[8];
    if (GetEnvironmentVariableW(L"SBX_WORKAROUND_HOOKS_LOG", flag, 8) == 0 || wcscmp(flag, L"1") != 0) return;
    wchar_t temp[MAX_PATH];
    DWORD n = GetTempPathW(MAX_PATH, temp);
    if (n == 0 || n >= MAX_PATH) return;
    std::wstring dir = std::wstring(temp) + L"sbx-workaround-hooks";
    CreateDirectoryW(dir.c_str(), nullptr);
    std::wstring path = dir + L"\\" + std::to_wstring(GetCurrentProcessId()) + L".log";
    logFile = CreateFileW(path.c_str(), FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_ALWAYS,
                          FILE_ATTRIBUTE_NORMAL, nullptr);
}

bool IsAppContainer()
{
    HANDLE token;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) return false;
    DWORD isAppContainer = 0, size = 0;
    BOOL ok = GetTokenInformation(token, TokenIsAppContainer, &isAppContainer, sizeof isAppContainer, &size);
    CloseHandle(token);
    return ok && isAppContainer != 0;
}

BOOL WINAPI HookWaitNamedPipeW(LPCWSTR name, DWORD timeout)
{
    if (name == nullptr || _wcsnicmp(name, PipePrefix, PipePrefixLength) != 0 ||
        _wcsnicmp(name + PipePrefixLength, LocalPrefix, LocalPrefixLength) == 0)
        return RealWaitNamedPipeW(name, timeout);

    std::wstring local = std::wstring(PipePrefix) + LocalPrefix + (name + PipePrefixLength);
    long count = ++rewritten;
    if (RealWaitNamedPipeW(local.c_str(), timeout))
    {
        Log(L"wait #" + std::to_wstring(count) + L" " + (name + PipePrefixLength) + L" local=ok");
        return TRUE;
    }
    DWORD error = GetLastError();
    if (error != ERROR_FILE_NOT_FOUND)
    {
        Log(L"wait #" + std::to_wstring(count) + L" " + (name + PipePrefixLength) + L" local=err" + std::to_wstring(error));
        SetLastError(error);
        return FALSE;
    }
    BOOL result = RealWaitNamedPipeW(name, timeout);
    error = GetLastError();
    long fell = ++fallbacks;
    if (result || error != ERROR_FILE_NOT_FOUND || fell % 1000 == 1)
        Log(L"wait #" + std::to_wstring(count) + L" " + (name + PipePrefixLength) + L" local=notfound fallback=" +
            (result ? std::wstring(L"ok") : L"err" + std::to_wstring(error)) + L" fallbacks=" + std::to_wstring(fell));
    SetLastError(error);
    return result;
}

// The find-named-pipe retry around one Find* call: `find(path)` runs the real function on a path.
template <typename Find>
HANDLE FindInContainer(LPCWSTR path, WIN32_FIND_DATAW* entry, Find find)
{
    HANDLE found = find(path);
    if (found != INVALID_HANDLE_VALUE) return found;
    DWORD error = GetLastError();
    std::wstring pattern, pipe;
    // Nothing found: the pipe file system answers a search with no match ERROR_NO_MORE_FILES, others ERROR_FILE_NOT_FOUND.
    if ((error != ERROR_NO_MORE_FILES && error != ERROR_FILE_NOT_FOUND) || entry == nullptr ||
        !workaround_hooks::ContainerPipePattern(path, sessionId, containerSidString.c_str(), pattern, pipe))
    {
        SetLastError(error);
        return found;
    }
    HANDLE inContainer = find(pattern.c_str());
    if (inContainer == INVALID_HANDLE_VALUE)
    {
        SetLastError(error);
        return found;
    }
    wcsncpy_s(entry->cFileName, pipe.c_str(), _TRUNCATE);
    entry->cAlternateFileName[0] = L'\0';
    Log(L"find #" + std::to_wstring(++foundPipes) + L" " + pipe + L" in container");
    return inContainer;
}

// kernelbase's FindFirstFileW doesn't go through the exported FindFirstFileExW, so both are hooked.
HANDLE WINAPI HookFindFirstFileW(LPCWSTR path, LPWIN32_FIND_DATAW data)
{
    return FindInContainer(path, data, [&](LPCWSTR p) { return RealFindFirstFileW(p, data); });
}

HANDLE WINAPI HookFindFirstFileExW(LPCWSTR path, FINDEX_INFO_LEVELS level, LPVOID data, FINDEX_SEARCH_OPS op,
                                   LPVOID filter, DWORD flags)
{
    // Both info levels fill a WIN32_FIND_DATAW.
    return FindInContainer(path, static_cast<WIN32_FIND_DATAW*>(data),
                           [&](LPCWSTR p) { return RealFindFirstFileExW(p, level, data, op, filter, flags); });
}

LSTATUS WINAPI HookRegOpenKeyExW(HKEY key, LPCWSTR subKey, DWORD options, REGSAM access, PHKEY result)
{
    LSTATUS status = RealRegOpenKeyExW(key, subKey, options, access, result);
    if (status != ERROR_ACCESS_DENIED || key != HKEY_CURRENT_USER || !workaround_hooks::IsAtOrBelow(subKey, VsCommonKey))
        return status;
    Log(L"registry #" + std::to_wstring(++hiddenKeys) + L" HKCU\\" + subKey + L" denied, answered not found");
    return ERROR_FILE_NOT_FOUND;
}

// A copy of `sd` whose DACL also allows this process's container SID read/write; the caller frees *acl.
// False: leave the pipe as asked (no DACL, a NULL DACL, or the copy failed).
bool WithContainerAccess(PSECURITY_DESCRIPTOR sd, SECURITY_DESCRIPTOR* out, PACL* acl)
{
    BOOL present = FALSE, defaulted = FALSE;
    PACL dacl = nullptr;
    if (!GetSecurityDescriptorDacl(sd, &present, &dacl, &defaulted) || !present || dacl == nullptr) return false;

    EXPLICIT_ACCESSW ea{};
    ea.grfAccessPermissions = FILE_GENERIC_READ | FILE_GENERIC_WRITE;
    ea.grfAccessMode = GRANT_ACCESS;
    ea.grfInheritance = NO_INHERITANCE;
    ea.Trustee.TrusteeForm = TRUSTEE_IS_SID;
    ea.Trustee.TrusteeType = TRUSTEE_IS_UNKNOWN;
    ea.Trustee.ptstrName = reinterpret_cast<LPWSTR>(containerSid);
    if (SetEntriesInAclW(1, &ea, dacl, acl) != ERROR_SUCCESS) return false;

    PSID owner = nullptr, group = nullptr;
    BOOL ownerDefaulted = FALSE, groupDefaulted = FALSE;
    SECURITY_DESCRIPTOR_CONTROL control = 0;
    DWORD revision = 0;
    if (!InitializeSecurityDescriptor(out, SECURITY_DESCRIPTOR_REVISION) ||
        !GetSecurityDescriptorOwner(sd, &owner, &ownerDefaulted) || !GetSecurityDescriptorGroup(sd, &group, &groupDefaulted) ||
        !GetSecurityDescriptorControl(sd, &control, &revision) ||
        (owner != nullptr && !SetSecurityDescriptorOwner(out, owner, ownerDefaulted)) ||
        (group != nullptr && !SetSecurityDescriptorGroup(out, group, groupDefaulted)) ||
        !SetSecurityDescriptorDacl(out, TRUE, *acl, FALSE) ||
        !SetSecurityDescriptorControl(out, SE_DACL_PROTECTED, control & SE_DACL_PROTECTED))
    {
        LocalFree(*acl);
        *acl = nullptr;
        return false;
    }
    return true;
}

HANDLE WINAPI HookCreateNamedPipeW(LPCWSTR name, DWORD openMode, DWORD pipeMode, DWORD maxInstances, DWORD outBuffer,
                                   DWORD inBuffer, DWORD timeout, LPSECURITY_ATTRIBUTES sa)
{
    SECURITY_DESCRIPTOR patched;
    PACL acl = nullptr;
    if (sa == nullptr || sa->lpSecurityDescriptor == nullptr || !WithContainerAccess(sa->lpSecurityDescriptor, &patched, &acl))
        return RealCreateNamedPipeW(name, openMode, pipeMode, maxInstances, outBuffer, inBuffer, timeout, sa);

    SECURITY_ATTRIBUTES copy = *sa;
    copy.lpSecurityDescriptor = &patched;
    HANDLE pipe = RealCreateNamedPipeW(name, openMode, pipeMode, maxInstances, outBuffer, inBuffer, timeout, &copy);
    DWORD error = GetLastError();
    LocalFree(acl);
    long count = ++patchedDacls;
    Log(L"dacl #" + std::to_wstring(count) + L" " + (name ? name : L"(null)") +
        (pipe == INVALID_HANDLE_VALUE ? L" create=err" + std::to_wstring(error) : std::wstring(L" create=ok")));
    SetLastError(error);
    return pipe;
}

BOOL WINAPI HookCreateProcessW(LPCWSTR application, LPWSTR commandLine, LPSECURITY_ATTRIBUTES processAttributes,
                               LPSECURITY_ATTRIBUTES threadAttributes, BOOL inheritHandles, DWORD flags, LPVOID environment,
                               LPCWSTR directory, LPSTARTUPINFOW startup, LPPROCESS_INFORMATION info)
{
    // The child's block: the one given (only a Unicode one is rewritten), or this process's own when none is given.
    std::wstring stripped;
    bool changed = false;
    if (environment != nullptr)
    {
        if (flags & CREATE_UNICODE_ENVIRONMENT)
            changed = workaround_hooks::WithoutVariable(static_cast<const wchar_t*>(environment), UnicodeOutputVariable, stripped);
    }
    else if (GetEnvironmentVariableW(UnicodeOutputVariable, nullptr, 0) != 0)
    {
        wchar_t* own = GetEnvironmentStringsW();
        if (own != nullptr)
        {
            changed = workaround_hooks::WithoutVariable(own, UnicodeOutputVariable, stripped);
            FreeEnvironmentStringsW(own);
        }
    }
    if (!changed)
        return RealCreateProcessW(application, commandLine, processAttributes, threadAttributes, inheritHandles, flags,
                                  environment, directory, startup, info);

    BOOL ok = RealCreateProcessW(application, commandLine, processAttributes, threadAttributes, inheritHandles,
                                 flags | CREATE_UNICODE_ENVIRONMENT, stripped.data(), directory, startup, info);
    DWORD error = GetLastError();
    long count = ++strippedEnvironments;
    std::wstring what = application ? application : (commandLine ? commandLine : L"(null)");
    if (what.size() > 120) what.resize(120);
    Log(L"env #" + std::to_wstring(count) + L" without " + UnicodeOutputVariable + L": " + what +
        (ok ? std::wstring(L" create=ok") : L" create=err" + std::to_wstring(error)));
    SetLastError(error);
    return ok;
}

BOOL WINAPI HookSetThreadPriority(HANDLE thread, int priority)
{
    const DWORD self = GetCurrentThreadId();
    if (!workaround_hooks::IsOwnThreadId(thread, self)) return RealSetThreadPriority(thread, priority);
    long count = ++refusedPriorities;
    Log(L"thread-priority #" + std::to_wstring(count) + L" refused: thread id " + std::to_wstring(self) + L" as handle");
    SetLastError(ERROR_INVALID_HANDLE);
    return FALSE;
}

// The launcher path's hooks (claude-voice), once per process; returns what the start line logs.
std::wstring InstallLauncherHooks()
{
    if (!IsAppContainer()) return L"inactive (not AppContainer)";
    wchar_t requested[256] = L"";
    DWORD n = GetEnvironmentVariableW(L"SBX_WORKAROUND_HOOKS", requested, 256);
    const wchar_t* list = n > 0 && n < 256 ? requested : nullptr;
    if (!workaround_hooks::HasHook(list, L"claude-voice")) return L"inactive (no hooks requested)";
    HMODULE kernelbase = GetModuleHandleW(L"kernelbase.dll");
    RealSetThreadPriority = kernelbase ? reinterpret_cast<SetThreadPriorityFn>(GetProcAddress(kernelbase, "SetThreadPriority")) : nullptr;
    if (RealSetThreadPriority == nullptr) return L"error: kernelbase!SetThreadPriority not found";
    DetourTransactionBegin();
    DetourUpdateThread(GetCurrentThread());
    DetourAttach(reinterpret_cast<PVOID*>(&RealSetThreadPriority), reinterpret_cast<PVOID>(&HookSetThreadPriority));
    LONG error = DetourTransactionCommit();
    if (error != NO_ERROR) return L"error: DetourTransactionCommit " + std::to_wstring(error);
    return L"hooked thread-priority";
}

// The profiler path's hooks, once per process; returns what the start line logs. `coreClr`: loaded by modern .NET.
std::wstring InstallHook(bool coreClr)
{
    static std::wstring outcome;
    if (!outcome.empty()) return outcome;

    // The CLR may release the profiler and unload its DLL; the patched code jumps into it, so it must stay.
    HMODULE self;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
                       reinterpret_cast<LPCWSTR>(&HookWaitNamedPipeW), &self);

    if (!IsAppContainer()) return outcome = L"inactive (not AppContainer)";

    wchar_t requested[256] = L"";
    DWORD n = GetEnvironmentVariableW(L"SBX_WORKAROUND_HOOKS", requested, 256);
    const wchar_t* list = n > 0 && n < 256 ? requested : nullptr;
    auto wants = [&](const wchar_t* hook) { return workaround_hooks::HasHook(list, hook) && workaround_hooks::InstalledIn(hook, coreClr); };
    const bool wantWait = wants(L"wait-named-pipe");
    const bool wantFind = wants(L"find-named-pipe");
    const bool wantRegistry = wants(L"vs-common-registry");
    const bool wantUnicode = wants(L"vs-unicode-output");
    if (!wantWait && !wantFind && !wantRegistry && !wantUnicode) return outcome = L"inactive (no hooks requested)";
    HMODULE kernelbase = GetModuleHandleW(L"kernelbase.dll");
    RealWaitNamedPipeW = kernelbase ? reinterpret_cast<WaitNamedPipeWFn>(GetProcAddress(kernelbase, "WaitNamedPipeW")) : nullptr;
    RealCreateNamedPipeW = kernelbase ? reinterpret_cast<CreateNamedPipeWFn>(GetProcAddress(kernelbase, "CreateNamedPipeW")) : nullptr;
    RealCreateProcessW = kernelbase ? reinterpret_cast<CreateProcessWFn>(GetProcAddress(kernelbase, "CreateProcessW")) : nullptr;
    RealFindFirstFileExW = kernelbase ? reinterpret_cast<FindFirstFileExWFn>(GetProcAddress(kernelbase, "FindFirstFileExW")) : nullptr;
    RealFindFirstFileW = kernelbase ? reinterpret_cast<FindFirstFileWFn>(GetProcAddress(kernelbase, "FindFirstFileW")) : nullptr;
    RealRegOpenKeyExW = kernelbase ? reinterpret_cast<RegOpenKeyExWFn>(GetProcAddress(kernelbase, "RegOpenKeyExW")) : nullptr;
    if (RealWaitNamedPipeW == nullptr || RealCreateNamedPipeW == nullptr || RealCreateProcessW == nullptr ||
        RealFindFirstFileExW == nullptr || RealFindFirstFileW == nullptr || RealRegOpenKeyExW == nullptr)
        return outcome = L"error: kernelbase functions not found";

    HANDLE token;
    if (OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token))
    {
        BYTE buffer[sizeof(TOKEN_APPCONTAINER_INFORMATION) + SECURITY_MAX_SID_SIZE];
        DWORD size = 0;
        if (GetTokenInformation(token, TokenAppContainerSid, buffer, sizeof buffer, &size))
        {
            auto* info = reinterpret_cast<TOKEN_APPCONTAINER_INFORMATION*>(buffer);
            haveContainerSid = info->TokenAppContainer != nullptr &&
                               CopySid(SECURITY_MAX_SID_SIZE, containerSid, info->TokenAppContainer);
        }
        CloseHandle(token);
    }
    LPWSTR sidText = nullptr;
    if (haveContainerSid && ConvertSidToStringSidW(containerSid, &sidText))
    {
        containerSidString = sidText;
        LocalFree(sidText);
    }
    ProcessIdToSessionId(GetCurrentProcessId(), &sessionId);

    DetourTransactionBegin();
    DetourUpdateThread(GetCurrentThread());
    std::wstring hooked;
    if (wantWait)
    {
        DetourAttach(reinterpret_cast<PVOID*>(&RealWaitNamedPipeW), reinterpret_cast<PVOID>(&HookWaitNamedPipeW));
        hooked += L" wait";
        if (haveContainerSid)
        {
            DetourAttach(reinterpret_cast<PVOID*>(&RealCreateNamedPipeW), reinterpret_cast<PVOID>(&HookCreateNamedPipeW));
            hooked += L" dacl";
        }
    }
    if (wantFind && !containerSidString.empty())
    {
        DetourAttach(reinterpret_cast<PVOID*>(&RealFindFirstFileExW), reinterpret_cast<PVOID>(&HookFindFirstFileExW));
        DetourAttach(reinterpret_cast<PVOID*>(&RealFindFirstFileW), reinterpret_cast<PVOID>(&HookFindFirstFileW));
        hooked += L" find";
    }
    if (wantRegistry)
    {
        DetourAttach(reinterpret_cast<PVOID*>(&RealRegOpenKeyExW), reinterpret_cast<PVOID>(&HookRegOpenKeyExW));
        hooked += L" registry";
    }
    if (wantUnicode)
    {
        DetourAttach(reinterpret_cast<PVOID*>(&RealCreateProcessW), reinterpret_cast<PVOID>(&HookCreateProcessW));
        hooked += L" env";
    }
    LONG error = DetourTransactionCommit();
    if (error != NO_ERROR) return outcome = L"error: DetourTransactionCommit " + std::to_wstring(error);
    return outcome = L"hooked" + hooked;
}

class Profiler final : public ICorProfilerCallback3
{
    std::atomic<ULONG> refs{1};

public:
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override
    {
        if (ppv == nullptr) return E_POINTER;
        if (riid == IID_IUnknown || riid == __uuidof(ICorProfilerCallback) || riid == __uuidof(ICorProfilerCallback2) ||
            riid == __uuidof(ICorProfilerCallback3))
        {
            *ppv = static_cast<ICorProfilerCallback3*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return ++refs; }
    ULONG STDMETHODCALLTYPE Release() override
    {
        ULONG n = --refs;
        if (n == 0) delete this;
        return n;
    }

    HRESULT STDMETHODCALLTYPE Initialize(IUnknown* info) override
    {
        OpenLog();
        wchar_t exe[MAX_PATH] = L"?";
        GetModuleFileNameW(nullptr, exe, MAX_PATH);
        const bool coreClr = IsCoreClr(info);
        std::wstring outcome = InstallHook(coreClr);
        Log(L"start pid=" + std::to_wstring(GetCurrentProcessId()) + L" bits=" + std::to_wstring(sizeof(void*) * 8) +
            L" runtime=" + (coreClr ? L"core" : L"framework") + L" appcontainer=" + (IsAppContainer() ? L"1" : L"0") + L" " +
            outcome + L" exe=" + exe);
        return S_OK;
    }

    // Modern .NET (CoreCLR) or .NET Framework, as the runtime reports itself; no ICorProfilerInfo3 → .NET Framework 2.0.
    static bool IsCoreClr(IUnknown* info)
    {
        ICorProfilerInfo3* info3 = nullptr;
        if (info == nullptr || FAILED(info->QueryInterface(__uuidof(ICorProfilerInfo3), reinterpret_cast<void**>(&info3)))) return false;
        COR_PRF_RUNTIME_TYPE type = COR_PRF_DESKTOP_CLR;
        USHORT clrInstance = 0, major = 0, minor = 0, build = 0, qfe = 0;
        ULONG length = 0;
        HRESULT hr = info3->GetRuntimeInformation(&clrInstance, &type, &major, &minor, &build, &qfe, 0, &length, nullptr);
        info3->Release();
        return SUCCEEDED(hr) && type == COR_PRF_CORE_CLR;
    }
    HRESULT STDMETHODCALLTYPE Shutdown() override
    {
        Log(L"shutdown rewritten=" + std::to_wstring(rewritten.load()) + L" fallbacks=" + std::to_wstring(fallbacks.load()) +
            L" dacls=" + std::to_wstring(patchedDacls.load()) + L" finds=" + std::to_wstring(foundPipes.load()) + L" registry=" + std::to_wstring(hiddenKeys.load()) + L" envs=" + std::to_wstring(strippedEnvironments.load()));
        return S_OK;
    }

#pragma warning(push)
#pragma warning(disable : 4100)  // generated stubs ignore their parameters
#include "callback_stubs.inc"
#pragma warning(pop)
};

class ClassFactory final : public IClassFactory
{
public:
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override
    {
        if (ppv == nullptr) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IClassFactory)
        {
            *ppv = static_cast<IClassFactory*>(this);
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return 2; }
    ULONG STDMETHODCALLTYPE Release() override { return 1; }
    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* outer, REFIID riid, void** ppv) override
    {
        if (outer != nullptr) return CLASS_E_NOAGGREGATION;
        auto* p = new (std::nothrow) Profiler();
        if (p == nullptr) return E_OUTOFMEMORY;
        HRESULT hr = p->QueryInterface(riid, ppv);
        p->Release();
        return hr;
    }
    HRESULT STDMETHODCALLTYPE LockServer(BOOL) override { return S_OK; }
};

ClassFactory factory;

}  // namespace

extern "C" HRESULT STDAPICALLTYPE DllGetClassObject(REFCLSID rclsid, REFIID riid, LPVOID* ppv)
{
    if (ppv == nullptr) return E_POINTER;
    *ppv = nullptr;
    if (rclsid != ClsidWorkaroundHooks) return CLASS_E_CLASSNOTAVAILABLE;
    return factory.QueryInterface(riid, ppv);
}

extern "C" HRESULT STDAPICALLTYPE DllCanUnloadNow() { return S_FALSE; }

// Loaded by the launcher: DetourRestoreAfterWith finds the payload DetourCreateProcessWithDllsW left, and restores the
// import table it changed. Loaded as a CLR profiler: no payload, nothing done here.
BOOL WINAPI DllMain(HINSTANCE, DWORD reason, LPVOID)
{
    if (DetourIsHelperProcess()) return TRUE;
    if (reason == DLL_PROCESS_ATTACH && DetourRestoreAfterWith())
    {
        OpenLog();
        wchar_t exe[MAX_PATH] = L"?";
        GetModuleFileNameW(nullptr, exe, MAX_PATH);
        std::wstring outcome = InstallLauncherHooks();
        Log(L"start pid=" + std::to_wstring(GetCurrentProcessId()) + L" bits=" + std::to_wstring(sizeof(void*) * 8) +
            L" launcher appcontainer=" + (IsAppContainer() ? L"1" : L"0") + L" " + outcome + L" exe=" + exe);
    }
    return TRUE;
}
