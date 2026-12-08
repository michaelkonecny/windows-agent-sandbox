using Sbx.Engine;

namespace Sbx.Engine.Tests.Bundle;

public sealed class BundleTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("sbx-bundle-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void DataFolderIsLocalAppDataSbxDataWithoutAnOverride(string? value) =>
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "sbx-data"),
            DataFolder.Default(_ => value).Root);

    [Fact]
    public void DataFolderIsTheFullPathSbxDataNames() =>
        Assert.Equal(@"D:\x\sbxsys", DataFolder.Default(name => name == "SBX_DATA" ? @"D:\x\sbxsys" : null).Root);

    [Theory]
    [InlineData(@"rel\data")]
    [InlineData(@"\no-drive")]
    public void ARelativeSbxDataIsRefusedNamingIt(string value)
    {
        var e = Assert.Throws<SbxException>(() => DataFolder.Default(_ => value));
        Assert.Equal($"SBX_DATA must be a full path: {value}", e.Message);
    }

    [Fact]
    public void InstallFolderIsTheExeFolderWithBundlePathsUnderIt()
    {
        var install = new InstallLayout(@"C:\tools\sbx");
        Assert.Equal(@"C:\tools\sbx\sbx.exe", install.SbxExe);
        Assert.Equal(@"C:\tools\sbx\git\usr\bin\bash.exe", install.BashExe);
        Assert.Equal(@"C:\tools\sbx\git\usr\bin\ptybridge.exe", install.PtyBridgeExe);
        Assert.Equal(@"C:\tools\sbx\git\post-install.bat", install.PostInstall);
        Assert.Equal(@"C:\tools\sbx\shims", install.Shims);
        Assert.Equal(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), InstallLayout.Current().Folder);
    }

    [Fact]
    public void ProvenanceFileIsRead()
    {
        var install = new InstallLayout(root);
        Assert.Null(BundleProvenance.Read(install));
        Directory.CreateDirectory(install.GitRoot);
        File.WriteAllText(install.Provenance, """
            {"gitForWindowsTag":"v2.98.0-rc0.windows.1","portableGitSha256":"fc8b","runtimeCommit":"2fa60dfe","runtimePatches":["0001-a.patch"]}
            """);
        var p = BundleProvenance.Read(install);
        Assert.NotNull(p);
        Assert.Equal(("v2.98.0-rc0.windows.1", "fc8b", "2fa60dfe"), (p.GitForWindowsTag, p.PortableGitSha256, p.RuntimeCommit));
        Assert.Equal(["0001-a.patch"], p.RuntimePatches);
    }

    [Fact]
    [Trait("Category", "integration")]
    public void InstallRunsPostInstallOnceAndWritesTheMarker()
    {
        var install = new InstallLayout(Path.Combine(root, "install"));
        var data = new DataFolder(Path.Combine(root, "data"));
        Directory.CreateDirectory(install.GitRoot);
        string counter = Path.Combine(root, "runs.txt");
        File.WriteAllText(install.PostInstall, $"@echo run>>\"{counter}\"\r\n@del \"%~f0\" & exit /b 0\r\n");   // deletes itself, like PortableGit's
        var installer = new BundleInstaller(install, data);
        Assert.False(installer.IsInstalled);

        installer.Install();
        installer.Install();

        Assert.True(installer.IsInstalled);
        Assert.True(File.Exists(data.InstalledMarker));
        Assert.Single(File.ReadAllLines(counter));
    }

    [Fact]
    [Trait("Category", "integration")]
    public void PostInstallSeesOnlyTheBundlesToolsOnPath()
    {
        var install = new InstallLayout(Path.Combine(root, "install"));
        var data = new DataFolder(Path.Combine(root, "data"));
        Directory.CreateDirectory(install.GitRoot);
        string seen = Path.Combine(root, "path.txt");
        File.WriteAllText(install.PostInstall, $"@echo %PATH%>\"{seen}\"\r\n@del \"%~f0\"\r\n");

        new BundleInstaller(install, data).Install();

        var entries = File.ReadAllText(seen).Trim().Split(';');
        Assert.Equal(Path.Combine(install.GitRoot, "ucrt64", "bin"), entries[0]);
        Assert.DoesNotContain(entries, e => e.Contains(@"Program Files\Git", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    [Trait("Category", "integration")]
    public void FailingPostInstallIsReportedAndLeavesNoMarker()
    {
        var install = new InstallLayout(Path.Combine(root, "install"));
        var data = new DataFolder(Path.Combine(root, "data"));
        Directory.CreateDirectory(install.GitRoot);
        File.WriteAllText(install.PostInstall, "@exit /b 3\r\n");

        var e = Assert.Throws<SbxException>(() => new BundleInstaller(install, data).Install());
        Assert.Contains("exit 3", e.Message);
        Assert.False(File.Exists(data.InstalledMarker));
    }
}
