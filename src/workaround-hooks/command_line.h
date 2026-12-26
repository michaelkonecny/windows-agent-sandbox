// with-hooks launcher: builds the child's command line (specs/workarounds/claude-voice/spec.md).
#pragma once

#include <string>

namespace workaround_hooks {

// One argument quoted by the MSVC rules, so CommandLineToArgvW / the CRT parse it back unchanged: as is when it
// has no space, tab or quote and isn't empty; otherwise in quotes, with backslashes doubled before a quote
// (an embedded one or the closing one) and embedded quotes escaped.
inline std::wstring QuoteArgument(const std::wstring& argument)
{
    if (!argument.empty() && argument.find_first_of(L" \t\"") == std::wstring::npos) return argument;
    std::wstring quoted = L"\"";
    size_t backslashes = 0;
    for (wchar_t c : argument)
    {
        if (c == L'\\')
        {
            ++backslashes;
            continue;
        }
        if (c == L'"')
        {
            quoted.append(backslashes * 2 + 1, L'\\');
        }
        else
        {
            quoted.append(backslashes, L'\\');
        }
        backslashes = 0;
        quoted += c;
    }
    quoted.append(backslashes * 2, L'\\');
    quoted += L'"';
    return quoted;
}

}  // namespace workaround_hooks
