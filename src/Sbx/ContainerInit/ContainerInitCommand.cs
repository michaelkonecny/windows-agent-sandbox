using System.ComponentModel;
using System.Diagnostics;

namespace Sbx;

/// <summary>
/// Container init: the container's first process. Creates the folder <c>GetTempPath</c> returns (the AppContainer temp
/// folder, which MXC doesn't create), then runs the shell on the same console and returns its exit code.
/// Must not touch Sbx.Engine: it runs before the temp folder exists and should start fast.
/// </summary>
internal static class ContainerInitCommand
{
    public const string Verb = "_container-init";
    public const int OwnFailure = 125;

    /// <summary><paramref name="rawCommandLine"/> is this process's whole command line; the shell's follows the first <c> -- </c>, verbatim.</summary>
    public static int Run(string rawCommandLine)
    {
        Console.CancelKeyPress += (_, e) => e.Cancel = true;   // the shell gets Ctrl+C; a handler isn't inherited, unlike "ignore"
        string? shell = ShellCommandLine(rawCommandLine);
        if (string.IsNullOrWhiteSpace(shell))
        {
            Console.Error.WriteLine($"sbx {Verb}: no command line after --");
            return OwnFailure;
        }
        try
        {
            Directory.CreateDirectory(Path.GetTempPath());
            var (file, arguments) = Split(shell);
            using var process = Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = false })
                ?? throw new Win32Exception("process did not start");
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.Error.WriteLine($"sbx {Verb}: cannot start {shell}: {e.Message}");
            return OwnFailure;
        }
    }

    internal static string? ShellCommandLine(string raw)
    {
        int at = raw.IndexOf(" -- ", StringComparison.Ordinal);
        return at < 0 ? null : raw[(at + 4)..].Trim();
    }

    /// <summary>First token (quoted or bare) is the program; the rest passes through as typed.</summary>
    internal static (string File, string Arguments) Split(string commandLine)
    {
        string s = commandLine.TrimStart();
        if (s.StartsWith('"'))
        {
            int close = s.IndexOf('"', 1);
            if (close < 0) return (s.Trim('"'), "");
            return (s[1..close], s[(close + 1)..].TrimStart());
        }
        int space = s.IndexOf(' ');
        return space < 0 ? (s, "") : (s[..space], s[(space + 1)..].TrimStart());
    }
}
