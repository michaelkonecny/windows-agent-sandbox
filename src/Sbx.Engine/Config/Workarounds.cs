namespace Sbx.Engine;

/// <summary>Config values of the workarounds.</summary>
internal static class Workarounds
{
    public static string ConfigValue(Workaround workaround) => workaround switch
    {
        Workaround.WaitNamedPipe => "wait-named-pipe",
        Workaround.FindNamedPipe => "find-named-pipe",
        Workaround.VsCommonRegistry => "vs-common-registry",
        Workaround.VsUnicodeOutput => "vs-unicode-output",
        Workaround.IntelZ7 => "intel-z7",
        Workaround.ClaudeVoice => "claude-voice",
        _ => throw new ArgumentOutOfRangeException(nameof(workaround)),
    };

    public static bool TryParse(string value, out Workaround workaround)
    {
        foreach (var w in Enum.GetValues<Workaround>())
            if (ConfigValue(w) == value) { workaround = w; return true; }
        workaround = default;
        return false;
    }
}
