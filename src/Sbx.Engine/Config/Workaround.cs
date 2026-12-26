namespace Sbx.Engine;

/// <summary>A named, temporary workaround for a platform gap (spec, Workarounds). Declaration order = listed order.</summary>
public enum Workaround
{
    /// <summary><c>wait-named-pipe</c>: hook DLL — pipe waits retried with <c>LOCAL\</c>, container SID on pipe DACLs.</summary>
    WaitNamedPipe,

    /// <summary><c>find-named-pipe</c>: hook DLL — pipe searches retried with the container's pipe path.</summary>
    FindNamedPipe,

    /// <summary><c>vs-common-registry</c>: hook DLL — a denied <c>HKCU\Software\Microsoft\VSCommon</c> reads as absent.</summary>
    VsCommonRegistry,

    /// <summary><c>vs-unicode-output</c>: hook DLL — <c>VS_UNICODE_OUTPUT</c> removed from children's environments.</summary>
    VsUnicodeOutput,

    /// <summary><c>intel-z7</c>: <c>ifort</c> / <c>icl</c> get <c>/Z7</c> — debug info in each object, no PDB server.</summary>
    IntelZ7,

    /// <summary><c>claude-voice</c>: hook DLL via the launcher — <c>SetThreadPriority</c> given a thread ID fails as on the host.</summary>
    ClaudeVoice,
}
