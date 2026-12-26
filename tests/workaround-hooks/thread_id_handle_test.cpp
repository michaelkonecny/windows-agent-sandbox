// Tests for thread_id_handle.h (E107): is a SetThreadPriority handle really the caller's thread ID.
// Built and run by tools/build_workaround_hooks.py; exit 0 = pass.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#include "thread_id_handle.h"

#include <cstdio>

namespace {

int failures = 0;

void Expect(const char* name, HANDLE handle, DWORD threadId, bool expected)
{
    bool ok = workaround_hooks::IsOwnThreadId(handle, threadId) == expected;
    std::printf("%s %s\n", ok ? "PASS" : "FAIL", name);
    if (!ok) ++failures;
}

HANDLE AsHandle(ULONG_PTR value) { return reinterpret_cast<HANDLE>(value); }

}  // namespace

int main()
{
    Expect("handle value = thread id", AsHandle(5116), 5116, true);
    Expect("handle value = this thread's id", AsHandle(GetCurrentThreadId()), GetCurrentThreadId(), true);
    Expect("another value", AsHandle(5120), 5116, false);
    Expect("GetCurrentThread() pseudo-handle", GetCurrentThread(), 5116, false);
    Expect("null handle", nullptr, 5116, false);

    std::printf("%s: %d failure(s)\n", failures ? "FAILED" : "OK", failures);
    return failures ? 1 : 0;
}
