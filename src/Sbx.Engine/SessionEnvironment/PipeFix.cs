namespace Sbx.Engine;

/// <summary>The <c>wait-named-pipe</c> workaround's session variables (spec, Session environment).</summary>
internal static class PipeFix
{
    /// <summary>The pipe hook DLL's COM class id; must match <c>src/pipefix</c>.</summary>
    public const string Clsid = "{2D2CAFA2-B237-4218-85EB-8743A6EC34AE}";

    public static IEnumerable<KeyValuePair<string, string>> Variables(InstallLayout install) =>
    [
        new("COR_ENABLE_PROFILING", "1"),
        new("COR_PROFILER", Clsid),
        new("COR_PROFILER_PATH_64", install.PipeFixDll64),
        new("COR_PROFILER_PATH_32", install.PipeFixDll32),
    ];

    /// <summary>A variable that would load another profiler or turn profiling off.</summary>
    public static bool IsProfilerVariable(string name) =>
        name.Equals("COR_ENABLE_PROFILING", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("COR_PROFILER", StringComparison.OrdinalIgnoreCase);
}
