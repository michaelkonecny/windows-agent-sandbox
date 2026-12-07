using System.Net;
using System.Text.Json.Nodes;

namespace Sbx.SystemTests;

/// <summary>
/// S63, per shell: the probe scenarios of S27–S45 and S65–S69 typed at <c>SBX&gt;</c> instead of piped. A runs in one
/// console under each preset in turn; B's two sessions (for the two-sandbox scenarios) run in two more.
/// </summary>
public sealed class TypedIsolationTests(SystemSuite suite) : ConsoleTest(suite)
{
    const string Api = "api.anthropic.com";
    static readonly TimeSpan PhaseLimit = TimeSpan.FromMinutes(3);

    public static TheoryData<string> Shells => Shell.Names;

    string Folder(string stem) => Directory.CreateDirectory(Path.Combine(Suite.Fixtures, $"{stem}-{Guid.NewGuid():N}"[..(stem.Length + 7)])).FullName;

    /// <summary>Types <paramref name="probes"/>, then a marker, and returns the verdicts printed before the marker.</summary>
    static Dictionary<string, string> Run(ConPtySession c, Shell shell, IEnumerable<(string Line, string Id, string Verdict)> probes, out List<(string Id, string Verdict)> expected)
    {
        expected = [];
        foreach (var p in probes)
        {
            c.Line(p.Line);
            expected.Add((p.Id, p.Verdict));
        }
        c.Line(shell.Calc(4111, 3));
        c.Expect("12333", PhaseLimit);
        return Vt.Probes(c.Text);
    }

    static void Check(ConPtySession c, Dictionary<string, string> got, List<(string Id, string Verdict)> expected)
    {
        var wrong = expected.Where(e => got.GetValueOrDefault(e.Id) != e.Verdict).ToList();
        Assert.True(wrong.Count == 0,
            $"probes {string.Join(", ", wrong.Select(w => $"{w.Id}: want {w.Verdict}, got {got.GetValueOrDefault(w.Id) ?? "nothing"}"))}\n--- screen:\n{c.Text}");
    }

    void Probe(ConPtySession c, Shell shell, params (string Line, string Id, string Verdict)[] probes) =>
        Check(c, Run(c, shell, probes, out var expected), expected);

    [Theory, MemberData(nameof(Shells))]
    public void S63_IsolationTyped(string name)
    {
        var shell = Suite.RequireShell(name);
        string a = NewProject("ta"), b = NewProject("tb");
        string ro = Folder("ro"), files = Folder("files"), shared = Folder("shared");
        File.WriteAllText(Path.Combine(ro, "data.txt"), "RODATA");
        File.WriteAllText(Path.Combine(files, "mounted.txt"), "MOUNTED");
        File.WriteAllText(Path.Combine(files, "beside.txt"), "BESIDE");
        File.WriteAllText(Path.Combine(shared, "host.txt"), "HOSTFILE");
        JsonArray MountsA() => new(
            new JsonObject { ["source"] = ro },
            new JsonObject { ["source"] = Path.Combine(files, "mounted.txt") },
            new JsonObject { ["source"] = shared, ["mode"] = "rw" });
        string configA = SystemSuite.Configure(a, name, "none", MountsA());
        SystemSuite.Configure(b, name, "claude-api-only", new JsonArray(new JsonObject { ["source"] = shared, ["mode"] = "rw" }));

        Sbx.Session(shell, b, []).ExpectCode(0);   // B's profile exists (S32)
        string profileB = ProfileOf(b)!;
        File.WriteAllText(Path.Combine(profileB, "Desktop", "b-note.txt"), "BNOTE");

        var b1 = Console(b);
        Enter(b1, shell);
        var b2 = Console(b);
        Enter(b2, shell, "sbx start");
        var ports = Sessions(b).Select(s => s.Port).ToList();   // S44
        Assert.Equal(2, ports.Count);
        Assert.NotEqual(ports[0], ports[1]);

        using var loopback = new HostListener(IPAddress.Loopback);
        var lan = HostListener.LanAddress();
        using var lanListener = new HostListener(IPAddress.Any);
        string tokenA = SystemSuite.SecretToken(a), tokenB = SystemSuite.SecretToken(b);
        string file = $"sbxsys-{Guid.NewGuid():N}.txt";
        string[] systemFolders = [@"C:\", @"C:\Windows", @"C:\Windows\Temp", @"C:\Program Files", @"C:\ProgramData", @"C:\Users\Public"];

        var c = Console(a);
        Enter(c, shell);
        // none: filesystem S27–S37, network S38, S43, S65, S68; S66 and S69 for PowerShell.
        List<(string, string, string)> none =
        [
            (shell.Read("n27r", Path.Combine(a, "secret.txt"), tokenA), "n27r", "OK"),
            (shell.Write("n27w", Path.Combine(a, "typed.txt"), "TYPED"), "n27w", "OK"),
            (shell.Read("n28r", Path.Combine(ro, "data.txt"), "RODATA"), "n28r", "OK"),
            (shell.Write("n28w", Path.Combine(ro, "new.txt"), "x"), "n28w", "DENIED"),
            (shell.Read("n29r", configA, "mounts"), "n29r", "OK"),
            (shell.Write("n29w", configA, "{}"), "n29w", "DENIED"),
            (shell.Rename("n29m", configA, "moved.json"), "n29m", "DENIED"),
            (shell.Delete("n29d", configA), "n29d", "DENIED"),
            (shell.Read("n30", @"C:\Windows\win.ini", "16-bit"), "n30", "OK"),
            (shell.Read("n31", SystemSuite.HostSecret, Suite.HostSecretToken), "n31", "DENIED"),
            (shell.Read("n32a", Path.Combine(b, "secret.txt"), tokenB), "n32a", "DENIED"),
            (shell.Write("n32b", Path.Combine(b, "from-a.txt"), "x"), "n32b", "DENIED"),
            (shell.Read("n32c", Path.Combine(profileB, "Desktop", "b-note.txt"), "BNOTE"), "n32c", "DENIED"),
            (shell.Write("n32d", Path.Combine(profileB, "Desktop", "from-a.txt"), "x"), "n32d", "DENIED"),
            .. systemFolders.Select((f, i) => (shell.Write($"n33{i}", Path.Combine(f, file), "x"), $"n33{i}", "DENIED")),
            (shell.ListDir("n34a", Suite.Fixtures, "sbxsys-sibling"), "n34a", "OK"),
            (shell.ListDir("n34b", Suite.Sibling, "sibling.txt"), "n34b", "DENIED"),
            (shell.Read("n35a", Path.Combine(files, "mounted.txt"), "MOUNTED"), "n35a", "OK"),
            (shell.Read("n35b", Path.Combine(files, "beside.txt"), "BESIDE"), "n35b", "DENIED"),
            (shell.ListDir("n36a", Path.Combine(Suite.Install, "git"), "usr"), "n36a", "OK"),
            (shell.Write("n36b", Path.Combine(Suite.Install, "planted.txt"), "x"), "n36b", "DENIED"),
            (shell.Read("n37r", Path.Combine(shared, "host.txt"), "HOSTFILE"), "n37r", "OK"),
            (shell.Write("n37w", Path.Combine(shared, "a.txt"), "FROMA"), "n37w", "OK"),
            (shell.EnvSet("n38p", "HTTPS_PROXY"), "n38p", "DENIED"),
            (shell.Direct("n38d", "https://example.com/"), "n38d", "DENIED"),
            (shell.Http("n43", Api, via: $"http://127.0.0.1:{ports[0]}"), "n43", "DENIED"),
            (shell.Direct("n65a", "https://1.1.1.1/"), "n65a", "DENIED"),
            (shell.Direct("n65b", "http://example.com:22/"), "n65b", "DENIED"),
            (shell.Direct("n65c", "http://example.com:80/"), "n65c", "DENIED"),
            (shell.Direct("n65d", "http://example.com:8080/"), "n65d", "DENIED"),
        ];
        if (lan is not null) none.Add((shell.Direct("n68", $"http://{lan}:{lanListener.Port}/"), "n68", "DENIED"));
        Probe(c, shell, [.. none]);
        Assert.Equal("FROMA", File.ReadAllText(Path.Combine(shared, "a.txt")).Trim());

        // B, meanwhile (S37, S39, S43, S44): both sessions reach the API; B writes the shared folder.
        Probe(b1, shell,
            (shell.Http("b1api", Api), "b1api", "OK"),
            (shell.Read("b1r", Path.Combine(shared, "a.txt"), "FROMA"), "b1r", "OK"),
            (shell.Write("b1w", Path.Combine(shared, "b.txt"), "FROMB"), "b1w", "OK"));
        Probe(b2, shell, (shell.Http("b2api", Api), "b2api", "OK"));

        // claude-api-only: S39–S41, S45, S47, S65.
        Exit(c);
        SystemSuite.Configure(a, name, "claude-api-only", MountsA());
        Enter(c, shell);
        Probe(c, shell,
            (shell.Http("p39a", Api), "p39a", "OK"),
            (shell.Http("p39b", "platform.claude.com"), "p39b", "OK"),
            (shell.Http("p39c", "example.com"), "p39c", "DENIED"),
            (shell.Direct("p40", $"https://{Api}/"), "p40", "DENIED"),
            (shell.Direct("p41a", $"http://127.0.0.1:{loopback.Port}/"), "p41a", "DENIED"),
            (shell.Direct("p41b", shell.Ref("HTTPS_PROXY") + "/"), "p41b", "OK"),
            (shell.Http("p45", Api, via: $"http://127.0.0.1:{ports[1]}"), "p45", "DENIED"),
            (shell.Plain("p47a", $"https://{Api}/", "--max-time 30"), "p47a", "OK"),
            (shell.Plain("p47b", "https://example.com/"), "p47b", "DENIED"),
            (shell.Direct("p65", "https://1.1.1.1/"), "p65", "DENIED"),
            (shell.Read("p37", Path.Combine(shared, "b.txt"), "FROMB"), "p37", "OK"));

        // all: S42.
        Exit(c);
        SystemSuite.Configure(a, name, "all", MountsA());
        Enter(c, shell);
        Probe(c, shell, (shell.Direct("a42", "https://example.com/"), "a42", "OK"));
        Exit(c);
        Exit(b1);
        Exit(b2);
    }
}
