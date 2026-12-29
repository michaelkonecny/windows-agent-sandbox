using Sbx.Engine;

namespace Sbx.Engine.Tests.Profiles;

public sealed class ProfileStoreTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("sbx-profiles-").FullName;
    readonly DataFolder data;
    readonly ProfileStore store;
    readonly string project;
    readonly SandboxRef sandbox;

    public ProfileStoreTests()
    {
        data = new DataFolder(Path.Combine(root, "data"));
        store = new ProfileStore(data);
        project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        sandbox = new SandboxRef(project, null);
    }

    public void Dispose() => TempTree.Delete(root);

    [Fact]
    public void IdIsStableShortAndIgnoresCaseAndTrailingSeparators()
    {
        string a = ProfileStore.IdFor(new SandboxRef(@"C:\Code\App", null));
        Assert.Equal(a, ProfileStore.IdFor(new SandboxRef(@"c:\code\app\", null)));
        Assert.Equal(a, ProfileStore.IdFor(new SandboxRef(@"C:\code\APP", @"C:\code\app\.sbx\config.json")));
        Assert.NotEqual(a, ProfileStore.IdFor(new SandboxRef(@"C:\code\app", @"C:\code\app\ci.json")));
        Assert.NotEqual(a, ProfileStore.IdFor(new SandboxRef(@"C:\code\app2", null)));
        Assert.InRange(a.Length, 1, 11);
        Assert.Equal(a.Length, ProfileStore.IdFor(new SandboxRef(@"D:\x", null)).Length);
    }

    [Fact]
    [Trait("Category", "integration")]
    public void FirstEnsureCreatesTheStandardLayoutAndAnEntrySecondReturnsTheSame()
    {
        var entry = store.Ensure(sandbox);

        Assert.Equal(project, entry.ProjectFolder);
        Assert.Equal(sandbox.EffectiveConfigPath, entry.ConfigPath);
        Assert.Null(entry.LastStart);
        Assert.Equal(Path.Combine(data.Profiles, entry.Id), entry.Profile.Root);
        foreach (string folder in entry.Profile.StandardFolders) Assert.True(Directory.Exists(folder), folder);
        Assert.True(File.Exists(Path.Combine(data.Profiles, entry.Id + ".json")));
        Assert.Equal(entry, store.Ensure(sandbox));
        Assert.Equal(entry, store.Find(sandbox));
    }

    [Fact]
    [Trait("Category", "integration")]
    public void ConcurrentEnsuresMakeOneFolderAndOneValidEntry()
    {
        Parallel.For(0, 16, _ => store.Ensure(sandbox));

        Assert.Single(Directory.GetDirectories(data.Profiles));
        Assert.Single(Directory.GetFiles(data.Profiles));
        Assert.Equal(project, store.Find(sandbox)!.ProjectFolder);
    }

    [Fact]
    [Trait("Category", "integration")]
    public void EntryNamingAnotherSandboxIsACollisionAndChangesNothing()
    {
        string id = ProfileStore.IdFor(sandbox);
        Directory.CreateDirectory(data.Profiles);
        string entryFile = Path.Combine(data.Profiles, id + ".json");
        File.WriteAllText(entryFile, """{"projectFolder":"C:\\other","configPath":"C:\\other\\.sbx\\config.json","lastStart":null}""");
        byte[] before = File.ReadAllBytes(entryFile);

        var e = Assert.Throws<ProfileException>(() => store.Ensure(sandbox));

        Assert.Contains(@"C:\other", e.Message);
        Assert.Equal(before, File.ReadAllBytes(entryFile));
        Assert.False(Directory.Exists(Path.Combine(data.Profiles, id)));
        Assert.Null(store.Find(sandbox));
    }

    [Fact]
    [Trait("Category", "integration")]
    public void EntryWithoutItsProfileFolderGetsTheFolderBack()
    {
        var entry = store.Ensure(sandbox);
        Directory.Delete(entry.Profile.Root, recursive: true);

        store.Ensure(sandbox);

        Assert.True(Directory.Exists(entry.Profile.Temp));
    }

    [Fact]
    [Trait("Category", "integration")]
    public void TouchAllAndOrphansIgnoringLeftoverTempFiles()
    {
        var a = store.Ensure(sandbox);
        var other = Directory.CreateDirectory(Path.Combine(root, "other")).FullName;
        var b = store.Ensure(new SandboxRef(other, null));
        Directory.CreateDirectory(Path.Combine(data.Profiles, "orphan1"));
        File.WriteAllText(Path.Combine(data.Profiles, a.Id + ".json.tmp-123"), "{ half");

        store.Touch(a.Id);

        Assert.NotNull(store.Find(sandbox)!.LastStart);
        Assert.InRange(store.Find(sandbox)!.LastStart!.Value, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(1));
        Assert.Equal(new[] { a.Id, b.Id }.Order(), store.All().Select(e => e.Id).Order());
        Assert.Equal(["orphan1"], store.Orphans());
    }

    [Fact]
    [Trait("Category", "integration")]
    public void EnsureLinksJunctionsFoldersHardlinksFilesAndRepairsSplitLinks()
    {
        var entry = store.Ensure(sandbox);
        string ssh = Directory.CreateDirectory(Path.Combine(root, "host", ".ssh")).FullName;
        File.WriteAllText(Path.Combine(ssh, "id"), "key");
        string tool = Path.Combine(root, "host", "tool.json");
        File.WriteAllText(tool, "v1");
        Mount[] mounts = [new(ssh, MountMode.ReadOnly, AliasPath.InProfile(".ssh")), new(tool, MountMode.ReadOnly, AliasPath.InProfile(@"cfg\tool.json"))];

        store.EnsureLinks(entry, mounts);

        string linkDir = Path.Combine(entry.Profile.Root, ".ssh"), linkFile = Path.Combine(entry.Profile.Root, @"cfg\tool.json");
        Assert.Equal(ssh, ReparsePoints.JunctionTarget(linkDir));
        Assert.Equal(FileLinks.Identity(tool), FileLinks.Identity(linkFile));

        var identity = FileLinks.Identity(linkFile);
        store.EnsureLinks(entry, mounts);
        Assert.Equal(identity, FileLinks.Identity(linkFile));   // a correct link is left alone

        File.WriteAllText(linkFile + ".new", "sandbox copy");   // atomic save inside the sandbox splits the link
        File.Move(linkFile + ".new", linkFile, overwrite: true);
        Assert.NotEqual(FileLinks.Identity(tool), FileLinks.Identity(linkFile));

        store.EnsureLinks(entry, mounts);

        Assert.Equal(FileLinks.Identity(tool), FileLinks.Identity(linkFile));
        Assert.Equal("v1", File.ReadAllText(linkFile));
    }

    [Fact]
    [Trait("Category", "integration")]
    public void EnsureLinksReplacesAFolderTheSandboxPutInPlaceOfAJunction()
    {
        var entry = store.Ensure(sandbox);
        string ssh = Directory.CreateDirectory(Path.Combine(root, "host", ".ssh")).FullName;
        string link = Path.Combine(entry.Profile.Root, ".ssh");
        Directory.CreateDirectory(link);
        File.WriteAllText(Path.Combine(link, "fake"), "x");

        store.EnsureLinks(entry, [new Mount(ssh, MountMode.ReadOnly, AliasPath.InProfile(".ssh"))]);

        Assert.Equal(ssh, ReparsePoints.JunctionTarget(link));
    }

    [Fact]
    [Trait("Category", "integration")]
    public void HardlinkSourceOnAnotherVolumeIsRefusedNamingTheMount()
    {
        string profileDrive = Path.GetPathRoot(data.Root)!;
        var other = DriveInfo.GetDrives().FirstOrDefault(d => d.IsReady && d.DriveType == DriveType.Fixed
            && !string.Equals(d.RootDirectory.FullName, profileDrive, StringComparison.OrdinalIgnoreCase));
        if (other is null) Assert.Skip("needs a second fixed volume");
        string source = Path.Combine(other.RootDirectory.FullName, $"sbx-test-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(source, "x");
            var entry = store.Ensure(sandbox);
            var e = Assert.Throws<ProfileException>(() => store.EnsureLinks(entry, [new Mount(source, MountMode.ReadOnly, AliasPath.InProfile("tool.json"))]));
            Assert.Contains(source, e.Message);
        }
        catch (UnauthorizedAccessException) { Assert.Skip("second volume not writable"); }
        finally { File.Delete(source); }
    }

    [Fact]
    [Trait("Category", "integration")]
    public void DeleteLeavesLinkTargetsIntactReportsLockedFilesAndARetryFinishes()
    {
        var entry = store.Ensure(sandbox);
        string ssh = Directory.CreateDirectory(Path.Combine(root, "host", ".ssh")).FullName;
        File.WriteAllText(Path.Combine(ssh, "id"), "key");
        string tool = Path.Combine(root, "host", "tool.json");
        File.WriteAllText(tool, "v1");
        store.EnsureLinks(entry, [new(ssh, MountMode.ReadOnly, AliasPath.InProfile(".ssh")), new(tool, MountMode.ReadOnly, AliasPath.InProfile("tool.json"))]);
        string locked = Path.Combine(entry.Profile.LocalAppData, "locked.db");
        File.WriteAllText(locked, "data");
        File.WriteAllText(Path.Combine(entry.Profile.Temp, "ro.txt"), "ro");
        File.SetAttributes(Path.Combine(entry.Profile.Temp, "ro.txt"), FileAttributes.ReadOnly);

        DeleteReport partial;
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            partial = store.Delete(entry.Id);

        Assert.False(partial.Complete);
        Assert.Contains(locked, partial.Failed);
        Assert.NotNull(store.Find(sandbox));
        Assert.Equal("key", File.ReadAllText(Path.Combine(ssh, "id")));
        Assert.Equal("v1", File.ReadAllText(tool));

        var retry = store.Delete(entry.Id);

        Assert.True(retry.Complete);
        Assert.Empty(retry.Failed);
        Assert.False(Directory.Exists(entry.Profile.Root));
        Assert.Null(store.Find(sandbox));
        Assert.Equal("key", File.ReadAllText(Path.Combine(ssh, "id")));
        Assert.Equal("v1", File.ReadAllText(tool));
    }

    [Fact]
    [Trait("Category", "integration")]
    public void SizeCountsProfileBytesWithoutFollowingLinks()
    {
        var entry = store.Ensure(sandbox);
        string big = Directory.CreateDirectory(Path.Combine(root, "host", "big")).FullName;
        File.WriteAllBytes(Path.Combine(big, "blob"), new byte[100_000]);
        store.EnsureLinks(entry, [new(big, MountMode.ReadOnly, AliasPath.InProfile("big"))]);
        File.WriteAllBytes(Path.Combine(entry.Profile.Temp, "a"), new byte[1234]);

        Assert.Equal(1234, store.Size(entry.Id));
    }

    [Fact]
    [Trait("Category", "integration")]
    public void SessionFolderGetsItsSessionLinksAndItsDeleteLeavesLinkTargetsIntact()
    {
        var entry = store.Ensure(sandbox);
        string cfg = Directory.CreateDirectory(Path.Combine(root, "host", "cfg")).FullName;
        File.WriteAllText(Path.Combine(cfg, "id"), "key");
        string settings = Path.Combine(root, "host", "settings.json");
        File.WriteAllText(settings, "v1");
        string shared = Directory.CreateDirectory(Path.Combine(root, "host", "shared")).FullName;
        Mount[] mounts =
        [
            new(cfg, MountMode.ReadOnly, AliasPath.InSession("cfg")),
            new(settings, MountMode.ReadOnly, AliasPath.InSession(@"claude\settings.json")),
            new(shared, MountMode.ReadOnly, AliasPath.InProfile("shared")),
        ];

        string folder = store.CreateSessionFolder(entry, "abc123", mounts);

        Assert.Equal(Path.Combine(entry.Profile.Root, "s", "abc123"), folder);
        Assert.Equal(cfg, ReparsePoints.JunctionTarget(Path.Combine(folder, "cfg")));
        Assert.Equal(FileLinks.Identity(settings), FileLinks.Identity(Path.Combine(folder, "claude", "settings.json")));
        Assert.False(Path.Exists(Path.Combine(entry.Profile.Root, "shared")));

        Assert.Empty(store.DeleteSessionFolder(entry, "abc123"));

        Assert.False(Directory.Exists(folder));
        Assert.Equal("key", File.ReadAllText(Path.Combine(cfg, "id")));
        Assert.Equal("v1", File.ReadAllText(settings));
    }

    [Fact]
    [Trait("Category", "integration")]
    public void ALockedFileKeepsTheSessionFolderAndALaterPruneRemovesIt()
    {
        var entry = store.Ensure(sandbox);
        string folder = store.CreateSessionFolder(entry, "abc123", []);
        string locked = Path.Combine(folder, "locked.db");
        File.WriteAllText(locked, "data");

        IReadOnlyList<string> failed;
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            failed = store.DeleteSessionFolder(entry, "abc123");

        Assert.Contains(locked, failed);
        Assert.True(Directory.Exists(folder));

        Assert.Empty(store.PruneSessionFolders(entry, _ => false));
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    [Trait("Category", "integration")]
    public void PruneDeletesOnlyThisSandboxsFoldersOfSessionsNotLive()
    {
        var entry = store.Ensure(sandbox);
        var other = store.Ensure(new SandboxRef(Directory.CreateDirectory(Path.Combine(root, "other")).FullName, null));
        string dead = store.CreateSessionFolder(entry, "dead1", []);
        string live = store.CreateSessionFolder(entry, "live1", []);
        string otherDead = store.CreateSessionFolder(other, "dead2", []);

        Assert.Empty(store.PruneSessionFolders(entry, id => id == "live1"));

        Assert.False(Directory.Exists(dead));
        Assert.True(Directory.Exists(live));
        Assert.True(Directory.Exists(otherDead));
    }
}
