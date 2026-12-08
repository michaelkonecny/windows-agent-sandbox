using System.Globalization;
using Sbx.Engine;

namespace Sbx;

/// <summary>Wording shared by the CLI and the TUI (spec: the TUI uses the CLI's wording).</summary>
internal static class CliFormat
{
    public const string AnotherSession = "sandbox already running. starting another session..";
    public const string LoginsNotice = "logins made inside the sandbox go with it";
    public const string FinishingSetup = "finishing sbx setup...";

    public static string State(SandboxState state) => state switch
    {
        SandboxState.Running r => $"running ({r.Sessions} {(r.Sessions == 1 ? "session" : "sessions")})",
        SandboxState.Stopped => "stopped",
        SandboxState.FolderMissing => "folder missing",
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };

    public static string Size(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return u == 0 ? $"{bytes} B" : string.Create(CultureInfo.InvariantCulture, $"{v:0.#} {units[u]}");
    }

    public static string Time(DateTimeOffset? t) =>
        t is { } v ? v.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "never";

    /// <summary>What a removed profile belonged to: <c>sandbox &lt;folder&gt; [(config …)]</c> or <c>orphaned profile &lt;id&gt;</c>.</summary>
    public static string Removed(RemovedProfile p) =>
        p.Ref is { } r ? $"sandbox {r.ProjectFolder}{(CustomConfig(r) is { } c ? $" (config {c})" : "")}" : $"orphaned profile {p.ProfileId}";

    /// <summary>A remove that hit locked files (no <c>error:</c> prefix).</summary>
    public static string RemoveIncomplete(RemovedProfile p) =>
        $"{Removed(p)}: {p.Failed.Count} item(s) could not be deleted (in use?), e.g. {p.Failed[0]}; run the command again";

    /// <summary>The config path when it isn't the default one; null otherwise.</summary>
    public static string? CustomConfig(SandboxRef r) => r.ConfigPath is { } c && !Paths.Equal(c, SandboxRef.DefaultConfigPath(r.ProjectFolder)) ? c : null;
}
