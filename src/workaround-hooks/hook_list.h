// SBX_WORKAROUND_HOOKS: the hooks sbx asks for — workaround names, comma-separated — and which of them a runtime gets
// (specs/workarounds/workaround-hooks-dll-spec.md).
#pragma once

#include <cwchar>
#include <cwctype>

namespace workaround_hooks {

// True when `list` names `hook` as one whole item; case and surrounding spaces ignored. A null list names nothing.
inline bool HasHook(const wchar_t* list, const wchar_t* hook)
{
    if (list == nullptr) return false;
    const size_t hookLength = std::wcslen(hook);
    for (const wchar_t* p = list; *p;)
    {
        while (*p == L' ' || *p == L',') ++p;
        const wchar_t* start = p;
        while (*p && *p != L',') ++p;
        const wchar_t* end = p;
        while (end > start && end[-1] == L' ') --end;
        if (static_cast<size_t>(end - start) == hookLength && _wcsnicmp(start, hook, hookLength) == 0) return true;
    }
    return false;
}

// True when the profiler path installs `hook` in a process of this runtime: .NET Framework gets every hook, modern .NET
// (CoreCLR, .NET 5 and later) only wait-named-pipe's — the others target Visual Studio's .NET Framework processes.
inline bool InstalledIn(const wchar_t* hook, bool coreClr)
{
    return !coreClr || _wcsicmp(hook, L"wait-named-pipe") == 0;
}

}  // namespace workaround_hooks
