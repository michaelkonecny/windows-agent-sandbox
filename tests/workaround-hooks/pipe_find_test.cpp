// Tests for pipe_find.h: the search pattern that finds a pipe in the process's own container. Built and run by
// tools/build_workaround_hooks.py; exit 0 = pass.
#include "pipe_find.h"

#include <cstdio>
#include <string>

namespace {

int failures = 0;

void Report(const char* name, bool ok)
{
    std::printf("%s %s\n", ok ? "PASS" : "FAIL", name);
    if (!ok) ++failures;
}

void ExpectPattern(const char* name, const wchar_t* path, const wchar_t* pattern, const wchar_t* pipe)
{
    std::wstring gotPattern, gotPipe;
    bool made = workaround_hooks::ContainerPipePattern(path, 1, L"S-1-15-2-1", gotPattern, gotPipe);
    Report(name, made && gotPattern == pattern && gotPipe == pipe);
}

void ExpectNone(const char* name, const wchar_t* path)
{
    std::wstring gotPattern, gotPipe;
    Report(name, !workaround_hooks::ContainerPipePattern(path, 1, L"S-1-15-2-1", gotPattern, gotPipe));
}

}  // namespace

int main()
{
    ExpectPattern("plain name under \\\\.\\pipe\\", L"\\\\.\\pipe\\abc",
                  L"\\\\.\\pipe\\Sessions?1?AppContainerNamedObjects?S-1-15-2-1?abc", L"abc");
    ExpectPattern("plain name under \\\\?\\pipe\\", L"\\\\?\\pipe\\abc",
                  L"\\\\?\\pipe\\Sessions?1?AppContainerNamedObjects?S-1-15-2-1?abc", L"abc");
    ExpectPattern("prefix case kept as given", L"\\\\.\\PIPE\\abc",
                  L"\\\\.\\PIPE\\Sessions?1?AppContainerNamedObjects?S-1-15-2-1?abc", L"abc");
    ExpectNone("wildcard *", L"\\\\.\\pipe\\ab*");
    ExpectNone("wildcard ?", L"\\\\.\\pipe\\a?c");
    ExpectNone("DOS wildcard <", L"\\\\.\\pipe\\a<c");
    ExpectNone("DOS wildcard >", L"\\\\.\\pipe\\a>c");
    ExpectNone("DOS wildcard \"", L"\\\\.\\pipe\\a\"c");
    ExpectNone("backslash in the name (LOCAL\\)", L"\\\\.\\pipe\\LOCAL\\abc");
    ExpectNone("empty name", L"\\\\.\\pipe\\");
    ExpectNone("not a pipe path", L"C:\\temp\\abc");
    ExpectNone("null", nullptr);

    std::printf("%s: %d failure(s)\n", failures ? "FAILED" : "OK", failures);
    return failures ? 1 : 0;
}
