using System.Text.RegularExpressions;

namespace Sbx.SystemTests;

/// <summary>Screen text from VT streams, and probe lines (<c>PROBE &lt;id&gt; OK|DENIED</c>) from it.</summary>
internal static partial class Vt
{
    [GeneratedRegex(@"\x1b\][^\x07\x1b]*(?:\x07|\x1b\\)")]
    private static partial Regex Osc();

    [GeneratedRegex(@"\x1b\[[0-?]*[ -/]*([@-~])")]
    private static partial Regex Csi();

    [GeneratedRegex(@"\x1b[()][0-9A-Za-z]|\x1b[@-Z\\-_=>78]")]
    private static partial Regex Esc();

    [GeneratedRegex(@"^PROBE (\S+) (OK|DENIED)\s*$", RegexOptions.Multiline)]
    private static partial Regex ProbeLine();

    [GeneratedRegex(@"\G(?:\x1b\][^\x07\x1b]*(?:\x07|\x1b\\)|\x1b\[[0-?]*[ -/]*[@-~]|\x1b[()][0-9A-Za-z]|\x1b[@-Z\\-_=>78])")]
    private static partial Regex Sequence();

    /// <summary>Whether a whole VT sequence starts at <paramref name="index"/> (false: cut off, more bytes to come).</summary>
    public static bool CompleteAt(string text, int index) => Sequence().Match(text, index).Success;

    /// <summary>VT sequences removed; cursor positioning becomes a newline (ConPTY may start lines that way).</summary>
    public static string Strip(string text)
    {
        text = Osc().Replace(text, "");
        text = Csi().Replace(text, m => m.Groups[1].Value is "H" or "f" ? "\n" : "");
        return Esc().Replace(text, "").Replace("\r", "");
    }

    /// <summary>Probe verdicts by id; an echoed command line never matches (it doesn't start with PROBE).</summary>
    public static Dictionary<string, string> Probes(string output) =>
        ProbeLine().Matches(Strip(output)).GroupBy(m => m.Groups[1].Value).ToDictionary(g => g.Key, g => g.Last().Groups[2].Value);
}
