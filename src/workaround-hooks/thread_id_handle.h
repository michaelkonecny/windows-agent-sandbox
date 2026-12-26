// claude-voice: which SetThreadPriority calls the hook refuses (specs/workarounds/claude-voice/spec.md).
#pragma once

#define WIN32_LEAN_AND_MEAN
#include <windows.h>

namespace workaround_hooks {

// True when `handle` is really the thread ID `threadId` passed as a handle — its value equals the ID.
// Pseudo-handles (GetCurrentThread() = -2) and null never equal an ID: IDs are small positive multiples of 4.
inline bool IsOwnThreadId(HANDLE handle, DWORD threadId)
{
    return handle != nullptr && reinterpret_cast<ULONG_PTR>(handle) == static_cast<ULONG_PTR>(threadId);
}

}  // namespace workaround_hooks
