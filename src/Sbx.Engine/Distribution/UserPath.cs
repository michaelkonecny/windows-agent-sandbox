namespace Sbx.Engine;

/// <summary>Adds and removes one folder in the user <c>PATH</c>, leaving every other entry as it was (distribution spec, Install / Uninstall).</summary>
internal static class UserPath
{
    public static void Add(IUserPathStore store, string folder)
    {
        var entries = Split(store.Read());
        if (entries.Any(e => Same(e, folder))) return;
        entries.Add(folder);
        store.Write(string.Join(';', entries));
    }

    public static void Remove(IUserPathStore store, string folder)
    {
        var entries = Split(store.Read());
        int removed = entries.RemoveAll(e => Same(e, folder));
        if (removed > 0) store.Write(string.Join(';', entries));
    }

    static List<string> Split(string? value) => [.. (value ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)];

    static bool Same(string entry, string folder) =>
        string.Equals(entry.Trim().TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
}
