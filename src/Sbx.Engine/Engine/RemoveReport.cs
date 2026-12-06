namespace Sbx.Engine;

/// <summary>What <c>sbx rm</c> deleted.</summary>
public sealed record RemoveReport(IReadOnlyList<RemovedProfile> Profiles)
{
    public bool Complete => Profiles.All(p => p.Complete);
    public long SizeBytes => Profiles.Sum(p => p.SizeBytes);
}
