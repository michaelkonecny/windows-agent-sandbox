using Sbx.Engine;

namespace Sbx.Engine.Tests;

internal sealed class FakeShellHost : IShellHost
{
    public HashSet<string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> AppExecLinks { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Variables { get; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SystemRoot"] = @"C:\Windows",
        ["ProgramFiles"] = @"C:\Program Files",
        ["LOCALAPPDATA"] = @"C:\Users\u\AppData\Local",
        ["PATH"] = @"C:\Windows\System32",
    };

    public bool FileExists(string path) => Files.Contains(path);

    public IEnumerable<string> Subfolders(string path)
    {
        string prefix = path.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Files.Where(f => f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(f => f[prefix.Length..].Split(Path.DirectorySeparatorChar))
            .Where(parts => parts.Length > 1)
            .Select(parts => prefix + parts[0])
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    public string? AppExecLinkTarget(string path) => AppExecLinks.GetValueOrDefault(path);

    string? IShellHost.Variable(string name) => Variables.GetValueOrDefault(name);
}
