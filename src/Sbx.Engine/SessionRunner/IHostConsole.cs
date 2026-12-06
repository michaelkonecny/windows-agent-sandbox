namespace Sbx.Engine;

/// <summary>The session host's console and standard streams, as SessionRunner uses them; faked in tests.</summary>
internal interface IHostConsole
{
    /// <summary>True when stdin is an interactive console (not a pipe or file).</summary>
    bool InputIsConsole { get; }
    Stream StandardInput { get; }
    Stream StandardOutput { get; }
    Stream StandardError { get; }
    /// <summary>Saves the console's modes and code pages; restores them on dispose (no-op without a console).</summary>
    IDisposable PreserveModes();
    /// <summary>Ignores Ctrl+C in this process until disposed; the shell gets it.</summary>
    IDisposable IgnoreCtrlC();
    /// <summary>Detaches from the console until disposed, so a container spawned meanwhile gets none of it.</summary>
    IDisposable Detached();
    /// <summary>Raw VT input and output, UTF-8.</summary>
    IRawConsole EnterRawVt();
}
