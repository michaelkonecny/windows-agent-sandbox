using System.ComponentModel;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Security;

namespace Sbx.Engine;

/// <summary>The current user's environment as Windows builds it for a new logon (<c>CreateEnvironmentBlock</c>).</summary>
internal static class LogonEnvironment
{
    public static unsafe Dictionary<string, string> ForCurrentUser()
    {
        if (!PInvoke.OpenProcessToken(PInvoke.GetCurrentProcess_SafeHandle(),
                TOKEN_ACCESS_MASK.TOKEN_QUERY | TOKEN_ACCESS_MASK.TOKEN_DUPLICATE | TOKEN_ACCESS_MASK.TOKEN_IMPERSONATE, out var token))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "cannot open the process token");
        using (token)
        {
            if (!PInvoke.CreateEnvironmentBlock(out void* block, token, false))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "cannot build the logon environment");
            try { return Parse((char*)block); }
            finally { PInvoke.DestroyEnvironmentBlock(block); }
        }
    }

    /// <summary>Parses a double-NUL-terminated <c>NAME=value</c> block; entries starting with <c>=</c> (per-drive cwd) skipped.</summary>
    static unsafe Dictionary<string, string> Parse(char* p)
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (*p != '\0')
        {
            string entry = new(p);
            p += entry.Length + 1;
            int eq = entry.IndexOf('=', 1);
            if (eq > 0) env[entry[..eq]] = entry[(eq + 1)..];
        }
        return env;
    }
}
