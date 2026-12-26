// Tests for command_line.h (E108): quoting one argument by the MSVC rules, checked against CommandLineToArgvW.
// Built and run by tools/build_workaround_hooks.py; exit 0 = pass.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>

#include "command_line.h"

#include <cstdio>
#include <string>

#pragma comment(lib, "shell32.lib")

namespace {

int failures = 0;

// The quoted form round-trips: as the second argument after a dummy program name, CommandLineToArgvW gives it back.
bool ParsesBack(const std::wstring& quoted, const std::wstring& original)
{
    std::wstring line = L"prog " + quoted;
    int argc = 0;
    LPWSTR* argv = CommandLineToArgvW(line.c_str(), &argc);
    bool ok = argv != nullptr && argc == 2 && original == argv[1];
    LocalFree(argv);
    return ok;
}

void Expect(const char* name, const wchar_t* argument, const wchar_t* expected)
{
    std::wstring quoted = workaround_hooks::QuoteArgument(argument);
    bool ok = quoted == expected && ParsesBack(quoted, argument);
    std::printf("%s %s\n", ok ? "PASS" : "FAIL", name);
    if (!ok)
    {
        std::wprintf(L"     got [%ls], expected [%ls]\n", quoted.c_str(), expected);
        ++failures;
    }
}

}  // namespace

int main()
{
    Expect("plain", L"abc", L"abc");
    Expect("empty", L"", L"\"\"");
    Expect("space", L"a b", L"\"a b\"");
    Expect("tab", L"a\tb", L"\"a\tb\"");
    Expect("quote", L"a\"b", L"\"a\\\"b\"");
    Expect("trailing backslash with space", L"a b\\", L"\"a b\\\\\"");
    Expect("backslashes before a quote", L"a\\\\\"b", L"\"a\\\\\\\\\\\"b\"");
    Expect("backslashes not before a quote kept", L"C:\\dir\\file", L"C:\\dir\\file");
    Expect("path with space", L"C:\\Program Files\\x", L"\"C:\\Program Files\\x\"");

    std::printf("%s: %d failure(s)\n", failures ? "FAILED" : "OK", failures);
    return failures ? 1 : 0;
}
