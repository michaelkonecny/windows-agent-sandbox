namespace Sbx.Engine;

/// <summary>One deleted sandbox profile; <paramref name="Ref"/> null for an orphan. Incomplete when files were locked.</summary>
public sealed record RemovedProfile(string ProfileId, SandboxRef? Ref, long SizeBytes, bool Complete, IReadOnlyList<string> Failed);
