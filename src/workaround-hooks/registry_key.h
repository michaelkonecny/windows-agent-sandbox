// vs-common-registry: which subkeys the hook answers "not found" for (spec, Workarounds).
#pragma once

#include <cwchar>

namespace workaround_hooks {

// True when `subKey` names `key` itself (a trailing backslash allowed) or a key below it; case ignored. Null: false.
inline bool IsAtOrBelow(const wchar_t* subKey, const wchar_t* key)
{
    if (subKey == nullptr) return false;
    const size_t length = std::wcslen(key);
    return _wcsnicmp(subKey, key, length) == 0 && (subKey[length] == L'\0' || subKey[length] == L'\\');
}

}  // namespace workaround_hooks
