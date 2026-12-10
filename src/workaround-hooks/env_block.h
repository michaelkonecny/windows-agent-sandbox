// Removing one variable from a Windows environment block: UTF-16 entries "NAME=value\0", then a final "\0".
#pragma once

#include <cwchar>
#include <string>

namespace workaround_hooks {

// True when the block holds `name` (case ignored, any number of times); `out` then gets the block without those
// entries, in the same order, ending with the block's terminating null (an empty block: two nulls). False: `out`
// is left alone.
inline bool WithoutVariable(const wchar_t* block, const wchar_t* name, std::wstring& out)
{
    const size_t nameLength = std::wcslen(name);
    auto matches = [&](const wchar_t* entry) {
        return _wcsnicmp(entry, name, nameLength) == 0 && entry[nameLength] == L'=';
    };

    bool found = false;
    for (const wchar_t* e = block; *e; e += std::wcslen(e) + 1) found = found || matches(e);
    if (!found) return false;

    std::wstring result;
    for (const wchar_t* e = block; *e; e += std::wcslen(e) + 1)
        if (!matches(e)) result.append(e).push_back(L'\0');
    if (result.empty()) result.push_back(L'\0');
    result.push_back(L'\0');
    out = std::move(result);
    return true;
}

}  // namespace workaround_hooks
