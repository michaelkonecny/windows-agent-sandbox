// Tests for hook_list.h: does SBX_WORKAROUND_HOOKS name a hook, and which hooks a runtime gets. Built and run by tools/build_workaround_hooks.py; exit 0 = pass.
#include "hook_list.h"

#include <cstdio>

namespace {

int failures = 0;

void Expect(const char* name, const wchar_t* list, const wchar_t* hook, bool expected)
{
    bool ok = workaround_hooks::HasHook(list, hook) == expected;
    std::printf("%s %s\n", ok ? "PASS" : "FAIL", name);
    if (!ok) ++failures;
}

void ExpectRuntime(const char* name, const wchar_t* hook, bool coreClr, bool expected)
{
    bool ok = workaround_hooks::InstalledIn(hook, coreClr) == expected;
    std::printf("%s %s\n", ok ? "PASS" : "FAIL", name);
    if (!ok) ++failures;
}

}  // namespace

int main()
{
    Expect("single name", L"wait-named-pipe", L"wait-named-pipe", true);
    Expect("first of two", L"wait-named-pipe,vs-unicode-output", L"wait-named-pipe", true);
    Expect("second of two", L"wait-named-pipe,vs-unicode-output", L"vs-unicode-output", true);
    Expect("absent", L"wait-named-pipe", L"vs-unicode-output", false);
    Expect("prefix of a listed name is not a match", L"wait-named-pipe-2", L"wait-named-pipe", false);
    Expect("listed name that is a prefix of the asked one", L"wait-named", L"wait-named-pipe", false);
    Expect("case ignored", L"WAIT-NAMED-PIPE", L"wait-named-pipe", true);
    Expect("spaces around names ignored", L" wait-named-pipe , vs-unicode-output ", L"vs-unicode-output", true);
    Expect("empty list", L"", L"wait-named-pipe", false);
    Expect("no variable (null)", nullptr, L"wait-named-pipe", false);

    // E109: which hooks a runtime gets.
    ExpectRuntime(".NET Framework: wait-named-pipe", L"wait-named-pipe", false, true);
    ExpectRuntime(".NET Framework: find-named-pipe", L"find-named-pipe", false, true);
    ExpectRuntime(".NET Framework: vs-common-registry", L"vs-common-registry", false, true);
    ExpectRuntime(".NET Framework: vs-unicode-output", L"vs-unicode-output", false, true);
    ExpectRuntime("modern .NET: wait-named-pipe", L"wait-named-pipe", true, true);
    ExpectRuntime("modern .NET: case ignored", L"Wait-Named-Pipe", true, true);
    ExpectRuntime("modern .NET: not find-named-pipe", L"find-named-pipe", true, false);
    ExpectRuntime("modern .NET: not vs-common-registry", L"vs-common-registry", true, false);
    ExpectRuntime("modern .NET: not vs-unicode-output", L"vs-unicode-output", true, false);
    ExpectRuntime("modern .NET: not an unknown name", L"something-else", true, false);

    std::printf("%s: %d failure(s)\n", failures ? "FAILED" : "OK", failures);
    return failures ? 1 : 0;
}
