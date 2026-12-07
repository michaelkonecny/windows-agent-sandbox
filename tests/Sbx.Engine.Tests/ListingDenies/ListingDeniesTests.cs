using Sbx.Engine;

namespace Sbx.Engine.Tests.ListingDeniesTests;

public class ListingDeniesTests
{
    static readonly string[] Skip = [@"C:\Windows", @"C:\Program Files", @"C:\Program Files (x86)", @"C:\ProgramData"];

    readonly FakeFolderView view = new(
        @"C:\Users\u\code\app\src",
        @"C:\Users\u\code\other",
        @"C:\Users\u\code\lib",
        @"C:\Users\u\Documents",
        @"C:\Users\u\AppData\Local",
        @"C:\Users\Public",
        @"C:\Users\v",
        @"C:\Windows\System32",
        @"C:\Program Files\Git",
        @"C:\Program Files\WindowsPowerShell",
        @"C:\ProgramData\Microsoft",
        @"C:\tools",
        @"C:\Program Files (x86)");

    [Fact]
    public void OneDeepGrantDeniesEverySiblingAtEveryAncestorLevel()
    {
        var denies = ListingDenies.Compute([@"C:\Users\u\code\app"], Skip, view);

        Assert.Equal(
            new[]
            {
                @"C:\tools",
                @"C:\Users\Public", @"C:\Users\v",
                @"C:\Users\u\AppData", @"C:\Users\u\Documents",
                @"C:\Users\u\code\lib", @"C:\Users\u\code\other",
            }.Order(StringComparer.OrdinalIgnoreCase),
            denies.Order(StringComparer.OrdinalIgnoreCase));
        Assert.DoesNotContain(@"C:\Users", denies);
        Assert.DoesNotContain(@"C:\Users\u", denies);
        Assert.DoesNotContain(@"C:\Users\u\code", denies);
        Assert.DoesNotContain(@"C:\Users\u\code\app", denies);
        Assert.DoesNotContain(@"C:\Users\u\code\app\src", denies);
    }

    [Fact]
    public void TwoGrantsSharingAncestorsDenyNeitherChainAndNoDuplicates()
    {
        var denies = ListingDenies.Compute([@"C:\Users\u\code\app", @"C:\Users\u\AppData\Local"], Skip, view);

        Assert.DoesNotContain(@"C:\Users\u\AppData", denies);
        Assert.DoesNotContain(@"C:\Users\u\AppData\Local", denies);
        Assert.DoesNotContain(@"C:\Users\u\code", denies);
        Assert.Contains(@"C:\Users\u\Documents", denies);
        Assert.Equal(denies.Count, denies.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void JunctionsAmongSiblingsAreSkipped()
    {
        view.Add(@"C:\Documents and Settings", junction: true);
        view.Add(@"C:\Users\u\code\link", junction: true);

        var denies = ListingDenies.Compute([@"C:\Users\u\code\app"], Skip, view);

        Assert.DoesNotContain(@"C:\Documents and Settings", denies);
        Assert.DoesNotContain(@"C:\Users\u\code\link", denies);
    }

    [Fact]
    public void DefaultTreesAndTheirContentsAndProgramDataAreSkipped()
    {
        var denies = ListingDenies.Compute([@"C:\Program Files\Git\usr\bin", @"C:\Users\u\code\app"], Skip, view);

        Assert.DoesNotContain(@"C:\Windows", denies);
        Assert.DoesNotContain(@"C:\Program Files", denies);
        Assert.DoesNotContain(@"C:\Program Files (x86)", denies);
        Assert.DoesNotContain(@"C:\ProgramData", denies);
        Assert.DoesNotContain(@"C:\Program Files\WindowsPowerShell", denies);
        Assert.DoesNotContain(denies, d => d.StartsWith(@"C:\Program Files\", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AGrantNestedInAnotherDeniesNothingInsideTheOuterGrant()
    {
        view.Add(@"C:\Users\u\code\app\.sandbox");
        view.Add(@"C:\Users\u\code\app\repo\deep");

        var denies = ListingDenies.Compute([@"C:\Users\u\code\app\.sandbox", @"C:\Users\u\code\app"], Skip, view);

        Assert.DoesNotContain(denies, d => Paths.IsUnder(d, @"C:\Users\u\code\app"));
        Assert.Contains(@"C:\Users\u\code\other", denies);
    }

    [Fact]
    public void AFileGrantDeniesTheSiblingFoldersOfItsFolder()
    {
        view.Add(@"C:\Users\u\code\app\.git");
        var denies = ListingDenies.Compute([@"C:\Users\u\code\app\README.md"], Skip, view);

        Assert.Contains(@"C:\Users\u\code\app\src", denies);
        Assert.Contains(@"C:\Users\u\code\app\.git", denies);
    }
}
