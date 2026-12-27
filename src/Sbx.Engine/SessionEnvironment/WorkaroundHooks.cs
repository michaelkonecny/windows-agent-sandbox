namespace Sbx.Engine;

/// <summary>Session variables of the workaround-hooks DLL (specs/workarounds/workaround-hooks-dll-spec.md).</summary>
internal static class WorkaroundHooks
{
    /// <summary>The hook DLL's COM class id; must match <c>src/workaround-hooks</c>.</summary>
    public const string Clsid = "{2D2CAFA2-B237-4218-85EB-8743A6EC34AE}";

    /// <summary>Names the hooks the DLL installs: the hook workarounds that are on.</summary>
    public const string HooksVariable = "SBX_WORKAROUND_HOOKS";

    /// <summary>The launcher sbx's <c>claude</c> starts the real one through (workaround <c>claude-voice</c>).</summary>
    public const string LauncherVariable = "SBX_CLAUDE_LAUNCHER";

    /// <summary>Workarounds implemented by the hook DLL.</summary>
    public static bool IsHookWorkaround(Workaround w) => IsProfilerLoaded(w) || w is Workaround.ClaudeVoice;

    /// <summary>Hook workarounds whose hooks the DLL installs as a CLR profiler; <c>claude-voice</c>'s come with the launcher.</summary>
    public static bool IsProfilerLoaded(Workaround w) => w is Workaround.WaitNamedPipe or Workaround.FindNamedPipe or Workaround.VsCommonRegistry
        or Workaround.VsUnicodeOutput;

    /// <summary>The hook workarounds among <paramref name="on"/>, in listed order; empty when none.</summary>
    public static IReadOnlyList<Workaround> Hooks(IEnumerable<Workaround> on) =>
        [.. Enum.GetValues<Workaround>().Where(w => IsHookWorkaround(w) && on.Contains(w))];

    public static IEnumerable<KeyValuePair<string, string>> Variables(InstallLayout install, IReadOnlyList<Workaround> hooks)
    {
        if (hooks.Any(IsProfilerLoaded))
        {
            yield return new("COR_ENABLE_PROFILING", "1");
            yield return new("COR_PROFILER", Clsid);
            yield return new("COR_PROFILER_PATH_64", install.WorkaroundHooksDll64);
            yield return new("COR_PROFILER_PATH_32", install.WorkaroundHooksDll32);
        }
        if (hooks.Contains(Workaround.WaitNamedPipe))   // modern .NET reads its own variables: its owner-only pipes need the DACL hook too
        {
            yield return new("CORECLR_ENABLE_PROFILING", "1");
            yield return new("CORECLR_PROFILER", Clsid);
            yield return new("CORECLR_PROFILER_PATH_64", install.WorkaroundHooksDll64);
            yield return new("CORECLR_PROFILER_PATH_32", install.WorkaroundHooksDll32);
        }
        yield return new(HooksVariable, string.Join(',', hooks.Select(Workarounds.ConfigValue)));
        if (hooks.Contains(Workaround.ClaudeVoice)) yield return new(LauncherVariable, install.WorkaroundHooksLauncher);
    }

    /// <summary>Why the config's <paramref name="name"/> can't be set with these hook workarounds on — it would override a
    /// variable sbx sets for them — or null when it can.</summary>
    public static string? Clash(string name, IReadOnlyList<Workaround> hooks)
    {
        bool profilerVariable = name.Equals("COR_ENABLE_PROFILING", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("COR_PROFILER", StringComparison.OrdinalIgnoreCase);
        if (profilerVariable && hooks.Where(IsProfilerLoaded).ToList() is [var profiled, ..])
            return $"conflicts with workaround {Workarounds.ConfigValue(profiled)} — sbx loads its hook DLL as the CLR profiler, and a process loads only one";
        bool coreProfilerVariable = name.Equals("CORECLR_ENABLE_PROFILING", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("CORECLR_PROFILER", StringComparison.OrdinalIgnoreCase);
        if (coreProfilerVariable && hooks.Contains(Workaround.WaitNamedPipe))
            return "conflicts with workaround wait-named-pipe — sbx loads its hook DLL as the .NET profiler, and a process loads only one";
        if (name.Equals(HooksVariable, StringComparison.OrdinalIgnoreCase) && hooks is [var first, ..])
            return $"conflicts with workaround {Workarounds.ConfigValue(first)} — sbx names the hooks to install there";
        if (name.Equals(LauncherVariable, StringComparison.OrdinalIgnoreCase) && hooks.Contains(Workaround.ClaudeVoice))
            return "conflicts with workaround claude-voice — sbx starts claude through its launcher there";
        return null;
    }
}
