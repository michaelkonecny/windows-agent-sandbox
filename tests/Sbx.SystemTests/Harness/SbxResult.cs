namespace Sbx.SystemTests;

/// <summary>One finished <c>sbx</c> run.</summary>
public sealed record SbxResult(string[] Args, int Code, string Stdout, string Stderr)
{
    public string Output => Stdout + Stderr;

    /// <summary>The session's sbx log (a <c>start</c> only), shown when an expectation fails.</summary>
    public string? Log { get; init; }

    string Transcript => $"--- sbx {string.Join(' ', Args)} (exit {Code})\n--- stdout:\n{Vt.Strip(Stdout)}\n--- stderr:\n{Stderr}" +
        (Log is null ? "" : $"\n--- session log:\n{Log}");

    public Dictionary<string, string> Probes => Vt.Probes(Stdout);

    /// <summary>Fails with the whole transcript unless every probe has its expected verdict.</summary>
    public SbxResult Expect(params (string Id, string Verdict)[] expected)
    {
        var got = Probes;
        var wrong = expected.Where(e => got.GetValueOrDefault(e.Id) != e.Verdict).ToList();
        Assert.True(wrong.Count == 0,
            $"probes {string.Join(", ", wrong.Select(w => $"{w.Id}: want {w.Verdict}, got {got.GetValueOrDefault(w.Id) ?? "nothing"}"))}\n{Transcript}");
        return this;
    }

    public SbxResult ExpectCode(int code)
    {
        Assert.True(Code == code, $"exit {Code}, want {code}\n{Transcript}");
        return this;
    }

    /// <summary>A refusal: one <c>error:</c> line naming <paramref name="named"/>, exit 1, no stack trace.</summary>
    public SbxResult ExpectError(params string[] named)
    {
        ExpectCode(1);
        string err = Stderr.Trim();
        Assert.True(err.StartsWith("error: ", StringComparison.Ordinal), $"stderr: {err}");
        Assert.DoesNotContain('\n', err);
        Assert.DoesNotContain("   at ", Output);
        foreach (string n in named) Assert.Contains(n, err, StringComparison.OrdinalIgnoreCase);
        return this;
    }
}
