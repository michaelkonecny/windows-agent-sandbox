namespace Sbx.Engine;

/// <summary>A session that failed to start or run; the message names the session log.</summary>
public sealed class SessionFailed(string message, string logPath) : SbxException(message)
{
    public string LogPath => logPath;
}
