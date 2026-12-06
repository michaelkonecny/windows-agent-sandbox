namespace Sbx.Engine;

/// <summary>A failure with a one-line message for the user.</summary>
public class SbxException(string message) : Exception(message);
