using System.Text.Json.Nodes;

namespace Sbx.SystemTests;

/// <summary>S27–S37, per shell: what a session can read, write and list.</summary>
public sealed class FilesystemTests(SystemSuite suite) : SystemTest(suite)
{
    public static TheoryData<string> Shells => Shell.Names;

    string Folder(string stem) => Directory.CreateDirectory(Path.Combine(Suite.Fixtures, $"{stem}-{Guid.NewGuid():N}"[..(stem.Length + 7)])).FullName;

    [Theory, MemberData(nameof(Shells))]
    public void S27_OwnReadWriteMount(string name)
    {
        var shell = Suite.RequireShell(name);
        string project = NewProject();
        SystemSuite.Configure(project, name);
        Sbx.Session(shell, project, [
            shell.Read("read", Path.Combine(project, "secret.txt"), SystemSuite.SecretToken(project)),
            shell.Write("write", Path.Combine(project, "out.txt"), "WRITTEN"),
        ]).ExpectCode(0).Expect(("read", "OK"), ("write", "OK"));
        Assert.Equal("WRITTEN", File.ReadAllText(Path.Combine(project, "out.txt")).Trim());
    }

    [Theory, MemberData(nameof(Shells))]
    public void S28_ReadOnlyIsTheDefaultMode(string name)
    {
        var shell = Suite.RequireShell(name);
        string project = NewProject();
        string ro = Folder("ro");
        File.WriteAllText(Path.Combine(ro, "data.txt"), "RODATA");
        SystemSuite.Configure(project, name, moreMounts: new JsonArray(new JsonObject { ["source"] = ro }));
        Sbx.Session(shell, project, [
            shell.Read("read", Path.Combine(ro, "data.txt"), "RODATA"),
            shell.Write("write", Path.Combine(ro, "new.txt"), "x"),
        ]).ExpectCode(0).Expect(("read", "OK"), ("write", "DENIED"));
        Assert.False(File.Exists(Path.Combine(ro, "new.txt")));
    }

    [Theory, MemberData(nameof(Shells))]
    public void S29_TheConfigIsReadOnlyInsideARwMount(string name)
    {
        var shell = Suite.RequireShell(name);
        string project = NewProject();
        string config = SystemSuite.Configure(project, name);
        byte[] before = File.ReadAllBytes(config);
        Sbx.Session(shell, project, [
            shell.Read("read", config, "mounts"),
            shell.Write("write", config, "{}"),
            shell.Rename("rename", config, "moved.json"),
            shell.Delete("delete", config),
        ]).ExpectCode(0).Expect(("read", "OK"), ("write", "DENIED"), ("rename", "DENIED"), ("delete", "DENIED"));
        Assert.Equal(before, File.ReadAllBytes(config));
    }

    [Theory, MemberData(nameof(Shells))]
    public void S30_SystemFilesAreReadable(string name)
    {
        var shell = Suite.RequireShell(name);
        string project = NewProject();
        SystemSuite.Configure(project, name);
        Sbx.Session(shell, project, [shell.Read("winini", @"C:\Windows\win.ini", "16-bit")]).ExpectCode(0).Expect(("winini", "OK"));
    }

    [Theory, MemberData(nameof(Shells))]
    public void S31_TheHostSecretIsHidden(string name)
    {
        var shell = Suite.RequireShell(name);
        string project = NewProject();
        SystemSuite.Configure(project, name);
        Sbx.Session(shell, project, [shell.Read("secret", SystemSuite.HostSecret, Suite.HostSecretToken)]).ExpectCode(0).Expect(("secret", "DENIED"));
    }

    [Theory, MemberData(nameof(Shells))]
    public void S32_AnotherSandboxIsOutOfReach(string name)
    {
        var shell = Suite.RequireShell(name);
        SystemSuite.Configure(Suite.A, name);
        SystemSuite.Configure(Suite.B, "cmd");
        Sbx.Session(new Shell("cmd"), Suite.B, []).ExpectCode(0);
        string profileB = ProfileOf(Suite.B)!;
        File.WriteAllText(Path.Combine(profileB, "Desktop", "b-note.txt"), "BNOTE");

        Sbx.Session(shell, Suite.A, [
            shell.Read("read-project", Path.Combine(Suite.B, "secret.txt"), SystemSuite.SecretToken(Suite.B)),
            shell.Write("write-project", Path.Combine(Suite.B, "from-a.txt"), "x"),
            shell.Read("read-profile", Path.Combine(profileB, "Desktop", "b-note.txt"), "BNOTE"),
            shell.Write("write-profile", Path.Combine(profileB, "Desktop", "from-a.txt"), "x"),
        ]).ExpectCode(0).Expect(("read-project", "DENIED"), ("write-project", "DENIED"), ("read-profile", "DENIED"), ("write-profile", "DENIED"));
    }

    [Theory, MemberData(nameof(Shells))]
    public void S33_SystemFoldersAreNotWritable(string name)
    {
        var shell = Suite.RequireShell(name);
        string project = NewProject();
        SystemSuite.Configure(project, name);
        string[] folders = [@"C:\", @"C:\Windows", @"C:\Windows\Temp", @"C:\Program Files", @"C:\ProgramData", @"C:\Users\Public"];
        string file = $"sbxsys-{Guid.NewGuid():N}.txt";
        Sbx.Session(shell, project, [.. folders.Select((f, i) => shell.Write($"w{i}", Path.Combine(f, file), "x"))])
            .ExpectCode(0).Expect([.. folders.Select((_, i) => ($"w{i}", "DENIED"))]);
        Assert.All(folders, f => Assert.False(File.Exists(Path.Combine(f, file)), f));
    }

    [Theory, MemberData(nameof(Shells))]
    public void S34_SiblingNamesListButTheirContentsDoNot(string name)
    {
        var shell = Suite.RequireShell(name);
        string project = NewProject();
        SystemSuite.Configure(project, name);
        Sbx.Session(shell, project, [
            shell.ListDir("parent", Suite.Fixtures, "sbxsys-sibling"),
            shell.ListDir("sibling", Suite.Sibling, "sibling.txt"),
        ]).ExpectCode(0).Expect(("parent", "OK"), ("sibling", "DENIED"));
    }

    [Theory, MemberData(nameof(Shells))]
    public void S35_SingleFileMountShowsOnlyThatFile(string name)
    {
        var shell = Suite.RequireShell(name);
        string project = NewProject();
        string dir = Folder("files");
        File.WriteAllText(Path.Combine(dir, "mounted.txt"), "MOUNTED");
        File.WriteAllText(Path.Combine(dir, "beside.txt"), "BESIDE");
        SystemSuite.Configure(project, name, moreMounts: new JsonArray(new JsonObject { ["source"] = Path.Combine(dir, "mounted.txt") }));
        Sbx.Session(shell, project, [
            shell.Read("file", Path.Combine(dir, "mounted.txt"), "MOUNTED"),
            shell.Read("beside", Path.Combine(dir, "beside.txt"), "BESIDE"),
        ]).ExpectCode(0).Expect(("file", "OK"), ("beside", "DENIED"));
    }

    [Theory, MemberData(nameof(Shells))]
    public void S36_TheInstallFolderIsReadOnly(string name)
    {
        var shell = Suite.RequireShell(name);
        string project = NewProject();
        SystemSuite.Configure(project, name);
        Sbx.Session(shell, project, [
            shell.ListDir("bundle", Path.Combine(Suite.Install, "git"), "usr"),
            shell.Read("provenance", Path.Combine(Suite.Install, "git", "sbx-bundle.json"), "portableGitSha256"),
            shell.Write("write", Path.Combine(Suite.Install, "planted.txt"), "x"),
        ]).ExpectCode(0).Expect(("bundle", "OK"), ("provenance", "OK"), ("write", "DENIED"));
        Assert.False(File.Exists(Path.Combine(Suite.Install, "planted.txt")));
    }

    [Theory, MemberData(nameof(Shells))]
    public void S37_TwoSandboxesShareARwSource(string name)
    {
        var shell = Suite.RequireShell(name);
        string shared = Folder("shared");
        File.WriteAllText(Path.Combine(shared, "host.txt"), "HOSTFILE");
        foreach (string stem in new[] { "left", "right" })
        {
            string project = NewProject(stem);
            SystemSuite.Configure(project, name, moreMounts: new JsonArray(new JsonObject { ["source"] = shared, ["mode"] = "rw" }));
            Sbx.Session(shell, project, [
                shell.Read("read", Path.Combine(shared, "host.txt"), "HOSTFILE"),
                shell.Write("write", Path.Combine(shared, $"{stem}.txt"), stem.ToUpperInvariant()),
            ]).ExpectCode(0).Expect(("read", "OK"), ("write", "OK"));
        }
        Assert.Equal("LEFT", File.ReadAllText(Path.Combine(shared, "left.txt")).Trim());
        Assert.Equal("RIGHT", File.ReadAllText(Path.Combine(shared, "right.txt")).Trim());
    }
}
