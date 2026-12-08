using System.Diagnostics;

namespace Sbx;

/// <summary>
/// The daily update check in its own process (<c>sbx _update-check</c>): it outlives quick commands such as <c>sbx list</c>,
/// so no command ever waits for GitHub (distribution spec, Update check).
/// </summary>
internal static class UpdateCheckProcess
{
    public const string Verb = "_update-check";

    public static void Spawn()
    {
        try
        {
            if (Environment.ProcessPath is not { } exe) return;
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add(Verb);
            Process.Start(psi)?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { CliApp.LogUnexpected(e); }
    }
}
