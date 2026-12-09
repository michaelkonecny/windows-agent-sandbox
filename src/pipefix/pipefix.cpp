// sbx pipe hook (spec, Workarounds: wait-named-pipe).
//
// Loaded into every .NET Framework process of a session as a CLR profiler (COR_ENABLE_PROFILING,
// COR_PROFILER, COR_PROFILER_PATH_32/_64). The profiler does nothing but hook kernelbase!WaitNamedPipeW:
// in an AppContainer, CreateNamedPipe / CreateFile put and find "\\.\pipe\X" in the container's namespace,
// but WaitNamedPipe looks outside it and fails with ERROR_FILE_NOT_FOUND. "\\.\pipe\LOCAL\X" names the same
// object and works with WaitNamedPipe, so the hook retries plain names with LOCAL\.
//
// kernel32!WaitNamedPipeW is a jmp through kernel32's import of WaitNamedPipeW, and kernel32!WaitNamedPipeA
// calls through that same import, so one hook on kernelbase covers every caller.
//
// Log: only with SBX_PIPEFIX_LOG=1, %TEMP%\sbx-pipefix\<pid>.log, one line at start and one per rewritten wait.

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

#include <atomic>
#include <cstdio>
#include <string>

namespace {

// {2D2CAFA2-B237-4218-85EB-8743A6EC34AE} — must match PipeFix.Clsid in Sbx.Engine.
constexpr CLSID ClsidPipeFix = {0x2d2cafa2, 0xb237, 0x4218, {0x85, 0xeb, 0x87, 0x43, 0xa6, 0xec, 0x34, 0xae}};

constexpr wchar_t PipePrefix[] = L"\\\\.\\pipe\\";
constexpr size_t PipePrefixLength = 9;
constexpr wchar_t LocalPrefix[] = L"LOCAL\\";
constexpr size_t LocalPrefixLength = 6;

using WaitNamedPipeWFn = BOOL(WINAPI*)(LPCWSTR, DWORD);
WaitNamedPipeWFn RealWaitNamedPipeW = nullptr;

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
    if (GetEnvironmentVariableW(L"SBX_PIPEFIX_LOG", flag, 8) == 0 || wcscmp(flag, L"1") != 0) return;
    wchar_t temp[MAX_PATH];
    DWORD n = GetTempPathW(MAX_PATH, temp);
    if (n == 0 || n >= MAX_PATH) return;
    std::wstring dir = std::wstring(temp) + L"sbx-pipefix";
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
    Log(L"wait #" + std::to_wstring(count) + L" " + (name + PipePrefixLength) + L" local=notfound fallback=" +
        (result ? std::wstring(L"ok") : L"err" + std::to_wstring(error)));
    SetLastError(error);
    return result;
}

// Hooks once per process; returns what the start line logs.
std::wstring InstallHook()
{
    static std::wstring outcome;
    if (!outcome.empty()) return outcome;

    // The CLR may release the profiler and unload its DLL; the patched code jumps into it, so it must stay.
    HMODULE self;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
                       reinterpret_cast<LPCWSTR>(&HookWaitNamedPipeW), &self);

    if (!IsAppContainer()) return outcome = L"inactive (not AppContainer)";
    HMODULE kernelbase = GetModuleHandleW(L"kernelbase.dll");
    RealWaitNamedPipeW = kernelbase ? reinterpret_cast<WaitNamedPipeWFn>(GetProcAddress(kernelbase, "WaitNamedPipeW")) : nullptr;
    if (RealWaitNamedPipeW == nullptr) return outcome = L"error: kernelbase!WaitNamedPipeW not found";

    DetourTransactionBegin();
    DetourUpdateThread(GetCurrentThread());
    DetourAttach(reinterpret_cast<PVOID*>(&RealWaitNamedPipeW), reinterpret_cast<PVOID>(&HookWaitNamedPipeW));
    LONG error = DetourTransactionCommit();
    return outcome = error == NO_ERROR ? L"hooked" : L"error: DetourTransactionCommit " + std::to_wstring(error);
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

    HRESULT STDMETHODCALLTYPE Initialize(IUnknown*) override
    {
        OpenLog();
        wchar_t exe[MAX_PATH] = L"?";
        GetModuleFileNameW(nullptr, exe, MAX_PATH);
        std::wstring outcome = InstallHook();
        Log(L"start pid=" + std::to_wstring(GetCurrentProcessId()) + L" bits=" + std::to_wstring(sizeof(void*) * 8) +
            L" appcontainer=" + (IsAppContainer() ? L"1" : L"0") + L" " + outcome + L" exe=" + exe);
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE Shutdown() override
    {
        Log(L"shutdown rewritten=" + std::to_wstring(rewritten.load()));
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
    if (rclsid != ClsidPipeFix) return CLASS_E_CLASSNOTAVAILABLE;
    return factory.QueryInterface(riid, ppv);
}

extern "C" HRESULT STDAPICALLTYPE DllCanUnloadNow() { return S_FALSE; }
