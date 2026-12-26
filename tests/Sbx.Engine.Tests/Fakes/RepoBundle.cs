namespace Sbx.Engine.Tests;

/// <summary>The repo's build outputs integration tests run against: the Git bundle from <c>tools/build_bundle.py</c>, sbx's source shims,
/// the workaround-hooks launcher.</summary>
internal static class RepoBundle
{
    public static string Root { get; } = FindRoot();

    public static string Bash => Path.Combine(Root, "artifacts", "bundle", "git", "usr", "bin", "bash.exe");

    /// <summary>The <c>shims</c> folder as it ships in the install folder.</summary>
    public static string Shims => Path.Combine(Root, "src", "shims");

    /// <summary>The claude-voice launcher from <c>tools/build_workaround_hooks.py</c>.</summary>
    public static string WithHooks => Path.Combine(Root, "artifacts", "workaround-hooks", "x64", "with-hooks.exe");

    static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "sbx.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? "";
    }
}
