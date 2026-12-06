namespace Sbx.Engine;

/// <summary>Config values of the network presets.</summary>
internal static class NetworkPresets
{
    public static string ConfigValue(NetworkPreset preset) => preset switch
    {
        NetworkPreset.None => "none",
        NetworkPreset.ClaudeApiOnly => "claude-api-only",
        NetworkPreset.All => "all",
        _ => throw new ArgumentOutOfRangeException(nameof(preset)),
    };

    public static bool TryParse(string value, out NetworkPreset preset)
    {
        foreach (var p in Enum.GetValues<NetworkPreset>())
            if (ConfigValue(p) == value) { preset = p; return true; }
        preset = default;
        return false;
    }
}
