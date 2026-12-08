using System.Diagnostics;

namespace Sbx.Tests.CliTests;

/// <summary>E79, CLI side: a relative <c>SBX_DATA</c> fails every command (spec, Data folder).</summary>
public sealed class DataFolderOverrideTests
{
    static string SbxExe => Path.Combine(AppContext.BaseDirectory, "sbx.exe");

    [Fact]
    public async Task ARelativeSbxDataFailsTheCommandNamingIt()
    {
        var ct = TestContext.Current.CancellationToken;
        var psi = new ProcessStartInfo(SbxExe, "list") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        psi.Environment["SBX_DATA"] = @"rel\data";
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        string stderr = await p.StandardError.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        Assert.Equal(1, p.ExitCode);
        Assert.Equal(@"error: SBX_DATA must be a full path: rel\data", stderr.Trim());
        Assert.Equal("", await stdout);
    }
}
