using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sbx.Engine;

/// <summary>The sandbox store, which is also the history: one entry file <c>p\&lt;id&gt;.json</c> and one profile folder <c>p\&lt;id&gt;\</c> per sandbox.</summary>
public sealed class ProfileStore(DataFolder data)
{
    const int ErrorNotSameDevice = 17;
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Short hash of the normalized project folder and config path: one sandbox always maps to one profile.</summary>
    public static string IdFor(SandboxRef s)
    {
        string key = $"{s.NormalizedFolder}|{s.EffectiveConfigPath}".ToUpperInvariant();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return Convert.ToHexStringLower(hash)[..10];
    }

    public ProfilePaths PathsFor(string id) => ProfilePaths.For(Path.Combine(data.Profiles, id));

    /// <summary>First start: entry + profile folders; later starts: recreates missing folders. Throws <see cref="ProfileException"/> on an id collision.</summary>
    public SandboxEntry Ensure(SandboxRef s)
    {
        string id = IdFor(s);
        var existing = ReadEntry(id);
        if (existing is not null && !Names(existing, s))
            throw new ProfileException($"sandbox id {id} is taken by {existing.ProjectFolder} ({existing.ConfigPath}); remove it with `sbx rm` first");

        var paths = PathsFor(id);
        foreach (string folder in paths.StandardFolders) Directory.CreateDirectory(folder);
        if (existing is null)
        {
            WriteEntry(id, new EntryFile(s.NormalizedFolder, s.EffectiveConfigPath, null));
            existing = ReadEntry(id) ?? throw new ProfileException($"cannot write the entry file of sandbox {id}");
            if (!Names(existing, s)) throw new ProfileException($"sandbox id {id} is taken by {existing.ProjectFolder}");
        }
        return ToEntry(id, existing);
    }

    public SandboxEntry? Find(SandboxRef s)
    {
        string id = IdFor(s);
        var e = ReadEntry(id);
        return e is not null && Names(e, s) ? ToEntry(id, e) : null;
    }

    public SandboxEntry? FindById(string id) => ReadEntry(id) is { } e ? ToEntry(id, e) : null;

    public IReadOnlyList<SandboxEntry> All()
    {
        if (!Directory.Exists(data.Profiles)) return [];
        return [.. Directory.EnumerateFiles(data.Profiles, "*.json")
            .Select(Path.GetFileNameWithoutExtension)
            .Select(id => (id, e: ReadEntry(id!)))
            .Where(x => x.e is not null)
            .Select(x => ToEntry(x.id!, x.e!))
            .OrderBy(e => e.ProjectFolder, Paths.Comparer)];
    }

    /// <summary>Ids of profile folders without an entry file.</summary>
    public IReadOnlyList<string> Orphans()
    {
        if (!Directory.Exists(data.Profiles)) return [];
        return [.. Directory.EnumerateDirectories(data.Profiles)
            .Select(Path.GetFileName)
            .Where(id => !File.Exists(Path.Combine(data.Profiles, id + ".json")))
            .Order()!];
    }

    public void Touch(string id)
    {
        var e = ReadEntry(id) ?? throw new ProfileException($"no sandbox {id}");
        WriteEntry(id, e with { LastStart = DateTimeOffset.UtcNow });
    }

    /// <summary>(Re)creates each <c>@profile/</c> link: a junction for a folder, a hardlink for a file. Correct links are left alone.</summary>
    public void EnsureLinks(SandboxEntry e, IEnumerable<Mount> mounts) => EnsureLinks(e.Profile, SandboxAlias.Profile, e.Profile.Root, mounts);

    /// <summary>Creates the session's folder with its <c>@session/</c> links (spec, Session folder); returns the folder.</summary>
    public string CreateSessionFolder(SandboxEntry e, string sessionId, IEnumerable<Mount> mounts)
    {
        string folder = e.Profile.SessionFolder(sessionId);
        Directory.CreateDirectory(folder);
        EnsureLinks(e.Profile, SandboxAlias.Session, folder, mounts);
        return folder;
    }

    /// <summary>Deletes the session's folder without following links; returns what couldn't be deleted.</summary>
    public IReadOnlyList<string> DeleteSessionFolder(SandboxEntry e, string sessionId)
    {
        string folder = e.Profile.SessionFolder(sessionId);
        var failed = new List<string>();
        if (Directory.Exists(folder)) DeleteTree(folder, failed);
        return failed;
    }

    /// <summary>Deletes the session folders whose session <paramref name="isLive"/> denies, asked per folder at delete time; returns what couldn't be deleted.</summary>
    public IReadOnlyList<string> PruneSessionFolders(SandboxEntry e, Func<string, bool> isLive)
    {
        var failed = new List<string>();
        if (!Directory.Exists(e.Profile.Sessions)) return failed;
        foreach (string folder in Directory.EnumerateDirectories(e.Profile.Sessions))
            if (!isLive(Path.GetFileName(folder))) DeleteTree(folder, failed);
        return failed;
    }

    static void EnsureLinks(ProfilePaths profile, SandboxAlias alias, string root, IEnumerable<Mount> mounts)
    {
        foreach (var m in mounts.Where(m => m.Target?.Alias == alias))
        {
            string link = Path.Combine(root, m.Target!.Relative);
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            if (Directory.Exists(m.Source)) EnsureJunction(link, m.Source);
            else EnsureHardlink(link, m.Source, profile.Root);
        }
    }

    /// <summary>Deletes the profile folder (never following links), then the entry; a file that can't be deleted keeps the entry.</summary>
    public DeleteReport Delete(string id)
    {
        string root = PathsFor(id).Root;
        var failed = new List<string>();
        long freed = 0;
        if (Directory.Exists(root)) freed = DeleteTree(root, failed);
        bool complete = failed.Count == 0;
        if (complete)
        {
            string entry = Path.Combine(data.Profiles, id + ".json");
            try { File.Delete(entry); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed.Add(entry); complete = false; }
        }
        return new DeleteReport(id, complete, freed, failed);
    }

    /// <summary>Bytes in the profile; links not followed.</summary>
    public long Size(string id)
    {
        string root = PathsFor(id).Root;
        return Directory.Exists(root) ? TreeSize(root) : 0;
    }

    static void EnsureJunction(string link, string source)
    {
        if (ReparsePoints.JunctionTarget(link) is { } target)
        {
            if (Paths.Equal(target, source)) return;
            ReparsePoints.RemoveJunction(link);
        }
        else if (Directory.Exists(link)) DeleteTree(link, []);
        else if (File.Exists(link)) DeleteFile(link);
        ReparsePoints.CreateJunction(link, source);
    }

    static void EnsureHardlink(string link, string source, string profileRoot)
    {
        if (!string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(profileRoot), StringComparison.OrdinalIgnoreCase))
            throw new ProfileException($"mount '{source}': a file linked into the profile must be on the profile's volume ({Path.GetPathRoot(profileRoot)})");
        if (File.Exists(link))
        {
            if (FileLinks.Identity(link) == FileLinks.Identity(source)) return;
            DeleteFile(link);
        }
        else if (ReparsePoints.JunctionTarget(link) is not null) ReparsePoints.RemoveJunction(link);
        else if (Directory.Exists(link)) DeleteTree(link, []);
        try { FileLinks.CreateHardLink(link, source); }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorNotSameDevice)
        {
            throw new ProfileException($"mount '{source}': a file linked into the profile must be on the profile's volume ({Path.GetPathRoot(profileRoot)})");
        }
    }

    /// <summary>Deletes a folder tree without following reparse points; returns bytes freed, adds what failed to <paramref name="failed"/>.</summary>
    static long DeleteTree(string dir, List<string> failed)
    {
        long freed = 0;
        IEnumerable<FileSystemInfo> children;
        try { children = new DirectoryInfo(dir).EnumerateFileSystemInfos().ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed.Add(dir); return 0; }

        foreach (var child in children)
        {
            try
            {
                if (child.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    if (child is DirectoryInfo) Directory.Delete(child.FullName);   // removes the link, not its target
                    else File.Delete(child.FullName);
                }
                else if (child is DirectoryInfo) freed += DeleteTree(child.FullName, failed);
                else
                {
                    long size = ((FileInfo)child).Length;
                    DeleteFile(child.FullName);
                    freed += size;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed.Add(child.FullName); }
        }
        if (!failed.Any(f => Paths.IsUnder(f, dir)))
        {
            try { Directory.Delete(dir); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed.Add(dir); }
        }
        return freed;
    }

    static void DeleteFile(string path)
    {
        var attrs = File.GetAttributes(path);
        if (attrs.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
        File.Delete(path);
    }

    static long TreeSize(string dir)
    {
        long total = 0;
        try
        {
            foreach (var child in new DirectoryInfo(dir).EnumerateFileSystemInfos())
            {
                if (child.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                total += child is FileInfo f ? f.Length : TreeSize(child.FullName);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return total;
    }

    static bool Names(EntryFile e, SandboxRef s) =>
        Paths.Equal(e.ProjectFolder, s.NormalizedFolder) && Paths.Equal(e.ConfigPath, s.EffectiveConfigPath);

    SandboxEntry ToEntry(string id, EntryFile e) => new(id, e.ProjectFolder, e.ConfigPath, e.LastStart, PathsFor(id));

    EntryFile? ReadEntry(string id)
    {
        string path = Path.Combine(data.Profiles, id + ".json");
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                var e = JsonSerializer.Deserialize<EntryFile>(File.ReadAllText(path));
                return e is { ProjectFolder.Length: > 0, ConfigPath.Length: > 0 } ? e : null;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException) { return null; }
            catch (IOException) when (attempt < 20) { Thread.Sleep(10); }   // another start is replacing it
        }
    }

    /// <summary>Writes to a temp file, then renames over the entry: readers never see half a file.</summary>
    void WriteEntry(string id, EntryFile e)
    {
        Directory.CreateDirectory(data.Profiles);
        string path = Path.Combine(data.Profiles, id + ".json");
        string tmp = $"{path}.tmp-{Guid.NewGuid():N}";
        File.WriteAllText(tmp, JsonSerializer.Serialize(e, Json));
        for (int attempt = 0; ; attempt++)
        {
            try { File.Move(tmp, path, overwrite: true); return; }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 20) { Thread.Sleep(10); }
            catch { File.Delete(tmp); throw; }
        }
    }

    sealed record EntryFile(
        [property: JsonPropertyName("projectFolder")] string ProjectFolder,
        [property: JsonPropertyName("configPath")] string ConfigPath,
        [property: JsonPropertyName("lastStart")] DateTimeOffset? LastStart);
}
