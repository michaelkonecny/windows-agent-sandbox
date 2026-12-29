namespace Sbx.Engine;

/// <summary>A folder a config can name inside the sandbox (spec, Configuration: sandbox aliases).</summary>
public enum SandboxAlias
{
    /// <summary><c>@profile</c> — the sandbox profile, shared by every session.</summary>
    Profile,

    /// <summary><c>@session</c> — the session folder, one per session (spec, Session folder).</summary>
    Session,
}
