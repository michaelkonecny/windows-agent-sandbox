namespace Sbx.Engine;

public sealed record LoadResult(SandboxConfig Config, IReadOnlyList<string> Warnings);
