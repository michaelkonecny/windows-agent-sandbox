using Sbx.Engine;

namespace Sbx.Engine.Tests.Bundle;

public sealed class BundleTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("sbx-bundle-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public void InstallFolderIsTheExeFolderWithBundlePathsUnderIt()
    {
        var install = new InstallLayout(@"C:\tools\sbx");
        Assert.Equal(@"C:\tools\sbx\sbx.exe", install.SbxExe);
        Assert.Equal(@"C:\tools\sbx\git\usr\bin\bash.exe", install.BashExe);
        Assert.Equal(@"C:\tools\sbx\git\usr\bin\ptybridge.exe", install.PtyBridgeExe);
        Assert.Equal(@"C:\tools\sbx\git\post-install.bat", install.PostInstall);
        Assert.Equal(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), InstallLayout.Current().Folder);
    }

    [Fact]
    public void ProvenanceFileIsRead()
    {
        var install = new InstallLayout(root);
        Assert.Null(BundleProvenance.Read(install));
        Directory.CreateDirectory(install.GitRoot);
        File.WriteAllText(install.Provenance, """
            {"gitForWindowsVersion":"2.56.1","portableGitSha256":"9dd0","runtimeSource":"git-for-windows/msys2-runtime PR #148","runtimeCommit":"684e544"}
            """);
        var p = BundleProvenance.Read(install);
        Assert.Equal(new BundleProvenance("2.56.1", "9dd0", "git-for-windows/msys2-runtime PR #148", "684e544"), p);
    }

    [Fact]
    [Trait("Category", "integration")]
    public void InstallRunsPostInstallOnceAndWritesTheMarker()
    {
        var install = new InstallLayout(Path.Combine(root, "install"));
        var data = new DataFolder(Path.Combine(root, "data"));
        Directory.CreateDirectory(install.GitRoot);
        string counter = Path.Combine(root, "runs.txt");
        File.WriteAllText(install.PostInstall, $"@echo run>>\"{counter}\"\r\n@exit /b 0\r\n");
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
