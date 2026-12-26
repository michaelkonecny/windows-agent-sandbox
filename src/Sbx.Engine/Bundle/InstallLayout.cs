namespace Sbx.Engine;

/// <summary>Paths inside sbx's install folder: sbx.exe, the Git bundle, the shims, the workaround files.</summary>
public sealed record InstallLayout(string Folder)
{
    public string SbxExe => Path.Combine(Folder, "sbx.exe");
    /// <summary>Scripts put first on git-bash's PATH: <c>claude</c> (spec, Claude Code status line).</summary>
    public string Shims => Path.Combine(Folder, "shims");
    /// <summary>The workaround-hooks DLLs (specs/workarounds/workaround-hooks-dll-spec.md).</summary>
    public string WorkaroundHooksDll64 => Path.Combine(Folder, "workaround-hooks", "x64", "workaround-hooks.dll");
    public string WorkaroundHooksDll32 => Path.Combine(Folder, "workaround-hooks", "x86", "workaround-hooks.dll");
    /// <summary>Starts a program with the x64 DLL loaded — sbx's <c>claude</c> with workaround <c>claude-voice</c>.</summary>
    public string WorkaroundHooksLauncher => Path.Combine(Folder, "workaround-hooks", "x64", "with-hooks.exe");
    /// <summary>MSBuild targets forced into C++ projects by workaround <c>intel-z7</c> (spec, Workarounds).</summary>
    public string IntelZ7Targets => Path.Combine(Folder, "msbuild", "sbx-intel-z7.targets");
    public string GitRoot => Path.Combine(Folder, "git");
    public string BashExe => Path.Combine(GitRoot, "usr", "bin", "bash.exe");
    public string PtyBridgeExe => Path.Combine(GitRoot, "usr", "bin", "ptybridge.exe");
    public string PostInstall => Path.Combine(GitRoot, "post-install.bat");
    public string Provenance => Path.Combine(GitRoot, "sbx-bundle.json");

    /// <summary>The layout of the running sbx.exe.</summary>
    public static InstallLayout Current() => new(AppContext.BaseDirectory.TrimEnd('\\'));
}
