using Sbx.Engine;

namespace Sbx.Engine.Tests;

/// <summary>An in-memory release source: installed or not, a current and a latest version; records downloads and the hand-over.</summary>
internal sealed class FakeReleaseSource : IReleaseSource
{
    bool installed = true;
    public bool IsInstalled { get => ThrowOnInstalled is { } e ? throw e : installed; set => installed = value; }
    /// <summary>Thrown by <see cref="IsInstalled"/>: Velopack failing to read its install.</summary>
    public Exception? ThrowOnInstalled { get; set; }
    public string? CurrentVersion { get; set; } = "0.1.3";
    /// <summary>The newest release; <see cref="Latest"/> returns it only when newer than <see cref="CurrentVersion"/>.</summary>
    public string? Newest { get; set; }
    public Exception? Throw { get; set; }
    public int Checks { get; private set; }
    public List<string> Calls { get; } = [];

    public string? Latest(TimeSpan timeout)
    {
        Checks++;
        if (Throw is { } e) throw e;
        return Newest is { } n && Velopack.SemanticVersion.Parse(n) > Velopack.SemanticVersion.Parse(CurrentVersion!) ? n : null;
    }

    public string Download(Action<int> progress)
    {
        Calls.Add("download");
        progress(50);
        progress(100);
        return Newest!;
    }

    public void ApplyAfterExit() => Calls.Add("apply");
}
