// Tests for env_block.h: removing one variable from a Windows environment block (UTF-16, entries "NAME=value\0",
// ending with an extra "\0"). Built and run by tools/build_workaround_hooks.py; exit code 0 = all pass.
#include "env_block.h"

#include <cstdio>
#include <string>

namespace {

int failures = 0;

// A block from entries: each gets its terminating null, then the block's final null. No entries: two nulls, the
// form CreateProcess expects for an empty Unicode block.
std::wstring Block(std::initializer_list<const wchar_t*> entries)
{
    std::wstring b;
    for (const wchar_t* e : entries) b.append(e).push_back(L'\0');
    if (b.empty()) b.push_back(L'\0');
    b.push_back(L'\0');
    return b;
}

void Check(const char* name, bool ok)
{
    std::printf("%s %s\n", ok ? "PASS" : "FAIL", name);
    if (!ok) ++failures;
}

void Expect(const char* name, std::initializer_list<const wchar_t*> in, std::initializer_list<const wchar_t*> out, bool removed)
{
    std::wstring block = Block(in);
    std::wstring result;
    bool did = workaround_hooks::WithoutVariable(block.c_str(), L"VS_UNICODE_OUTPUT", result);
    Check(name, did == removed && (!removed || result == Block(out)));
}

}  // namespace

int main()
{
    Expect("absent variable: nothing removed", {L"A=1", L"B=2"}, {L"A=1", L"B=2"}, false);
    Expect("first entry removed, rest kept in order", {L"VS_UNICODE_OUTPUT=208", L"A=1", L"B=2"}, {L"A=1", L"B=2"}, true);
    Expect("middle entry removed", {L"A=1", L"VS_UNICODE_OUTPUT=208", L"B=2"}, {L"A=1", L"B=2"}, true);
    Expect("last entry removed", {L"A=1", L"B=2", L"VS_UNICODE_OUTPUT=208"}, {L"A=1", L"B=2"}, true);
    Expect("name matched ignoring case", {L"A=1", L"vs_unicode_output=208"}, {L"A=1"}, true);
    Expect("longer name with the same prefix kept", {L"VS_UNICODE_OUTPUT_X=1", L"A=1"}, {L"VS_UNICODE_OUTPUT_X=1", L"A=1"}, false);
    Expect("drive-directory entries kept", {L"=C:=C:\\x", L"VS_UNICODE_OUTPUT=1", L"A=1"}, {L"=C:=C:\\x", L"A=1"}, true);
    Expect("only entry removed leaves an empty block", {L"VS_UNICODE_OUTPUT=1"}, {}, true);
    Expect("empty block unchanged", {}, {}, false);
    Expect("every occurrence removed", {L"VS_UNICODE_OUTPUT=1", L"A=1", L"VS_UNICODE_OUTPUT=2"}, {L"A=1"}, true);

    std::printf("%s: %d failure(s)\n", failures ? "FAILED" : "OK", failures);
    return failures ? 1 : 0;
}
