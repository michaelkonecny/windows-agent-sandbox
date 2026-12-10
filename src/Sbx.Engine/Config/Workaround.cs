namespace Sbx.Engine;

/// <summary>A named, temporary workaround for a platform gap (spec, Workarounds). Declaration order = listed order.</summary>
public enum Workaround
{
    /// <summary><c>wait-named-pipe</c>: hook DLL — pipe waits retried with <c>LOCAL\</c>, container SID on pipe DACLs.</summary>
    WaitNamedPipe,

    /// <summary><c>vs-unicode-output</c>: hook DLL — <c>VS_UNICODE_OUTPUT</c> removed from children's environments.</summary>
    VsUnicodeOutput,
}
