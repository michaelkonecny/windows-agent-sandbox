using System.Text;
using Sbx.Engine;

namespace Sbx.Engine.Tests.SessionRunnerTests;

public class SessionRunnerTests
{
    static readonly ContainerSpec Spec = new([], [], [], [@"C:\"], new NetworkSpec.None(), @"C:\", "cmd", new Dictionary<string, string>());
    readonly FakeLauncher launcher = new();
    readonly FakeHostConsole console = new();
    readonly ManualResetEvent stop = new(false);

    int Run(AttachMode mode, Action<uint>? started = null) => SessionRunner.Run(launcher, Spec, mode, stop, started, console);

    static string Esc(string s) => s.Replace("\x1b", "ESC").Replace("\x07", "BEL");

    [Fact]
    public void InheritModeSpawnsWithInheritedStdioAndReturnsTheExitCode()
    {
        uint? pid = null;
        launcher.OnSpawn = () => Task.Delay(50).ContinueWith(_ => launcher.Process.Exit(5));

        int code = Run(AttachMode.Inherit, p => pid = p);

        Assert.Equal(5, code);
        Assert.Equal(Stdio.Inherit, launcher.SpawnedWith);
        Assert.Equal(4242u, pid);
        Assert.Equal(["ignore ctrl+c", "preserve", "restore modes", "ctrl+c back"], console.Calls);
    }

    [Fact]
    public void VtRelayForwardsTypedInputAndResizesAndShowsContainerOutput()
    {
        launcher.Process.ExitWhenInputContains("q", 0);
        launcher.OnSpawn = () =>
        {
            console.Raw.Type(ConsoleEvent.Key('l'), ConsoleEvent.Key('l', down: false), ConsoleEvent.Key('s'), ConsoleEvent.Key('\r'));
            console.Raw.Type(ConsoleEvent.Key('\x1b'), ConsoleEvent.Key('['), ConsoleEvent.Key('A'), ConsoleEvent.Key('\x03'));
            console.Raw.TypeAfter(() => console.Raw.Size = (40, 120), ConsoleEvent.Resize());
            console.Raw.TypeAfter(() => launcher.Process.WriteOutput("hello from bash\r\n"), ConsoleEvent.Key('q'));
        };
        console.Raw.Size = (24, 80);

        int code = Run(AttachMode.VtRelay);

        Assert.Equal(0, code);
        Assert.Equal(Stdio.Pipes, launcher.SpawnedWith);
        string sent = Encoding.UTF8.GetString(launcher.Process.InputBytes);
        Assert.StartsWith(Esc("\x1b]777;24;80\x07"), Esc(sent));
        Assert.Contains("ls\r\x1b[A\x03", sent);
        Assert.Contains(Esc("\x1b]777;40;120\x07"), Esc(sent));
        Assert.EndsWith("q", sent);
        Assert.Contains("hello from bash", console.Raw.Written);
        Assert.True(console.Raw.Restored);
        Assert.Equal(["ignore ctrl+c", "detach", "reattach", "raw", "ctrl+c back"], console.Calls);
    }

    [Fact]
    public void VtRelayRestoresTheConsoleWhenTheRelayThrows()
    {
        console.Raw.ThrowOnRead = new InvalidOperationException("console gone");

        var e = Assert.Throws<ContainerException>(() => Run(AttachMode.VtRelay));

        Assert.Contains("console gone", e.Message);
        Assert.True(console.Raw.Restored);
        Assert.True(launcher.Process.Killed);
    }

    [Theory]
    [InlineData(AttachMode.VtRelay)]
    [InlineData(AttachMode.Inherit)]
    public void StopSignalKillsTheContainerRestoresTheConsoleAndReturns(AttachMode mode)
    {
        launcher.Process.KillExitCode = 137;
        launcher.OnSpawn = () => Task.Delay(50).ContinueWith(_ => stop.Set());

        int code = Run(mode);

        Assert.Equal(137, code);
        Assert.True(launcher.Process.Killed);
        if (mode == AttachMode.VtRelay) Assert.True(console.Raw.Restored);
        else Assert.Contains("restore modes", console.Calls);
    }

    [Fact]
    public void NonConsoleStdinPassesBytesThroughAndEofClosesTheContainersStdin()
    {
        console.InputIsConsole = false;
        console.StandardInput = new MemoryStream(Encoding.UTF8.GetBytes("echo hi\nexit 3\n"));
        launcher.OnSpawn = () => Task.Run(async () =>
        {
            while (!launcher.Process.InputClosed) await Task.Delay(10);
            launcher.Process.WriteOutput("hi\n");
            launcher.Process.Exit(3);
        });

        int code = Run(AttachMode.VtRelay);

        Assert.Equal(3, code);
        Assert.Equal("echo hi\nexit 3\n", Encoding.UTF8.GetString(launcher.Process.InputBytes));
        Assert.True(launcher.Process.InputClosed);
        Assert.Equal("hi\n", Encoding.UTF8.GetString(console.Out.ToArray()));
        Assert.DoesNotContain("raw", console.Calls);
    }
}
