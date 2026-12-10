// find-named-pipe: the search pattern that finds a pipe in the process's own container (spec, Workarounds).
#pragma once

#include <cwchar>
#include <string>

namespace workaround_hooks {

// For a search of one plain pipe, `\\.\pipe\<name>` or `\\?\pipe\<name>` (no wildcard, no backslash in <name>): true,
// with `pattern` = the same prefix + `Sessions?<session>?AppContainerNamedObjects?<sid>?<name>` — how the pipe file
// system lists a container's pipe, each `\` as `?` because a search pattern can't hold `\` — and `pipe` = <name>.
// Any other path (null included): false.
inline bool ContainerPipePattern(const wchar_t* path, unsigned long session, const wchar_t* sid, std::wstring& pattern,
                                 std::wstring& pipe)
{
    constexpr size_t PrefixLength = 9;  // "\\.\pipe\" or "\\?\pipe\"
    if (path == nullptr || std::wcslen(path) <= PrefixLength) return false;
    if (path[0] != L'\\' || path[1] != L'\\' || (path[2] != L'.' && path[2] != L'?') || path[3] != L'\\' ||
        _wcsnicmp(path + 4, L"pipe\\", 5) != 0)
        return false;
    const wchar_t* name = path + PrefixLength;
    if (std::wcspbrk(name, L"*?<>\"\\") != nullptr) return false;

    pattern.assign(path, PrefixLength);
    pattern += L"Sessions?" + std::to_wstring(session) + L"?AppContainerNamedObjects?" + sid + L"?" + name;
    pipe = name;
    return true;
}

}  // namespace workaround_hooks
