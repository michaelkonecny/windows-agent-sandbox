namespace Sbx.Engine;

/// <summary>What deleting a profile did; <paramref name="Failed"/> lists what couldn't be deleted (e.g. locked files).</summary>
public sealed record DeleteReport(string Id, bool Complete, long BytesFreed, IReadOnlyList<string> Failed);
