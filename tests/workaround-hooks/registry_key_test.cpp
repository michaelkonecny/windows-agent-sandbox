// Tests for registry_key.h: is a subkey path at or below a given key. Built and run by tools/build_workaround_hooks.py;
// exit 0 = pass.
#include "registry_key.h"

#include <cstdio>

namespace {

int failures = 0;

void Expect(const char* name, const wchar_t* subKey, bool expected)
{
    bool ok = workaround_hooks::IsAtOrBelow(subKey, L"Software\\Microsoft\\VSCommon") == expected;
    std::printf("%s %s\n", ok ? "PASS" : "FAIL", name);
    if (!ok) ++failures;
}

}  // namespace

int main()
{
    Expect("the key itself", L"Software\\Microsoft\\VSCommon", true);
    Expect("the key with a trailing backslash", L"Software\\Microsoft\\VSCommon\\", true);
    Expect("a key below", L"Software\\Microsoft\\VSCommon\\ConnectedUser", true);
    Expect("case ignored", L"SOFTWARE\\microsoft\\vscommon\\ConnectedUser", true);
    Expect("a sibling sharing the prefix", L"Software\\Microsoft\\VSCommonX", false);
    Expect("the parent", L"Software\\Microsoft", false);
    Expect("null", nullptr, false);

    std::printf("%s: %d failure(s)\n", failures ? "FAILED" : "OK", failures);
    return failures ? 1 : 0;
}
