using Sbx.Engine;

namespace Sbx.Engine.Tests;

/// <summary>A console that records what the runner did to it; raw-mode input comes from a script.</summary>
internal sealed class FakeHostConsole : IHostConsole
{
    public bool InputIsConsole { get; set; } = true;
    public Stream StandardInput { get; set; } = new MemoryStream();
    public MemoryStream Out { get; } = new();
    public Stream StandardOutput => Out;
    public Stream StandardError { get; } = new MemoryStream();

    public List<string> Calls { get; } = [];
    public FakeRawConsole Raw { get; } = new();

    public IDisposable PreserveModes() { Calls.Add("preserve"); return new Undo(() => Calls.Add("restore modes")); }
    public IDisposable IgnoreCtrlC() { Calls.Add("ignore ctrl+c"); return new Undo(() => Calls.Add("ctrl+c back")); }
    public IDisposable Detached() { Calls.Add("detach"); return new Undo(() => Calls.Add("reattach")); }
    public IRawConsole EnterRawVt() { Calls.Add("raw"); return Raw; }

    sealed class Undo(Action a) : IDisposable { public void Dispose() => a(); }
}
