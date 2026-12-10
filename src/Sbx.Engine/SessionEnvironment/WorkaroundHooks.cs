namespace Sbx.Engine;

/// <summary>The workaround-hooks DLL's session variables (specs/workarounds/workaround-hooks-dll-spec.md; spec, Session environment).</summary>
internal static class WorkaroundHooks
{
    /// <summary>The hook DLL's COM class id; must match <c>src/workaround-hooks</c>.</summary>
    public const string Clsid = "{2D2CAFA2-B237-4218-85EB-8743A6EC34AE}";

    /// <summary>Names the hooks the DLL installs: the hook workarounds that are on.</summary>
    public const string HooksVariable = "SBX_WORKAROUND_HOOKS";

    /// <summary>Workarounds implemented by the hook DLL.</summary>
    public static bool IsHookWorkaround(Workaround w) => w is Workaround.WaitNamedPipe or Workaround.FindNamedPipe or Workaround.VsCommonRegistry
        or Workaround.VsUnicodeOutput;

    /// <summary>The hook workarounds among <paramref name="on"/>, in listed order; empty when none.</summary>
    public static IReadOnlyList<Workaround> Hooks(IEnumerable<Workaround> on) =>
        [.. Enum.GetValues<Workaround>().Where(w => IsHookWorkaround(w) && on.Contains(w))];

    public static IEnumerable<KeyValuePair<string, string>> Variables(InstallLayout install, IReadOnlyList<Workaround> hooks) =>
    [
        new("COR_ENABLE_PROFILING", "1"),
        new("COR_PROFILER", Clsid),
        new("COR_PROFILER_PATH_64", install.WorkaroundHooksDll64),
        new("COR_PROFILER_PATH_32", install.WorkaroundHooksDll32),
        new(HooksVariable, string.Join(',', hooks.Select(Workarounds.ConfigValue))),
    ];

    /// <summary>A variable that would load another profiler, turn profiling off or change the hooks.</summary>
    public static bool IsReservedVariable(string name) =>
        name.Equals("COR_ENABLE_PROFILING", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("COR_PROFILER", StringComparison.OrdinalIgnoreCase)
        || name.Equals(HooksVariable, StringComparison.OrdinalIgnoreCase);
}
