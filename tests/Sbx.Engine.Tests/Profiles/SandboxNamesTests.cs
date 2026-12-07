using Sbx.Engine;

namespace Sbx.Engine.Tests.Profiles;

/// <summary>E73: the sandbox name rule (spec, Sandbox name).</summary>
public class SandboxNamesTests
{
    static readonly SandboxRef One = new(@"C:\one\app", null);
    static readonly SandboxRef Two = new(@"C:\two\APP", null);
    static readonly SandboxRef TwoCi = new(@"C:\two\APP", @"C:\two\APP\ci.json");
    static readonly SandboxRef Solo = new(@"C:\code\solo", null);
    static readonly SandboxRef SoloCi = new(@"C:\code\solo", @"C:\code\solo\ci.json");

    [Fact]
    public void ASingleSandboxIsNamedByItsFolder() =>
        Assert.Equal("solo", SandboxNames.Of(Solo, []));

    [Fact]
    public void NamesFollowTheRule()
    {
        var names = SandboxNames.For([One, Two, TwoCi, Solo, SoloCi]);

        Assert.Equal(@"C:\one\app", names[One]);                     // another folder is also named app, case ignored
        Assert.Equal(@"C:\two\APP (config.json)", names[Two]);       // ... and two sandboxes share this folder
        Assert.Equal(@"C:\two\APP (ci.json)", names[TwoCi]);
        Assert.Equal("solo (config.json)", names[Solo]);             // a unique folder name stays short
        Assert.Equal("solo (ci.json)", names[SoloCi]);
    }

    [Fact]
    public void OfCountsTheSandboxOnceWhenTheSetHoldsItToo()
    {
        Assert.Equal("solo", SandboxNames.Of(Solo, [Solo, One]));
        Assert.Equal("solo (ci.json)", SandboxNames.Of(SoloCi, [Solo, new SandboxRef(@"c:\code\solo\", @"C:\code\solo\ci.json")]));
    }
}
