namespace Sbx.Engine;

/// <summary>How SessionRunner connects a container to the host console.</summary>
public enum AttachMode
{
    /// <summary>The container shares the session host's console (cmd, powershell, pwsh).</summary>
    Inherit,
    /// <summary>The session host relays raw VT over pipes to ptybridge in the container (git-bash).</summary>
    VtRelay,
}
