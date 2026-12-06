using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sbx.Engine;

/// <summary>Runs the Git bundle's post-install step once and keeps the install marker.</summary>
internal sealed class BundleInstaller(InstallLayout install, DataFolder data)
{
    /// <summary>True once <c>sbx install</c> has run for this install folder.</summary>
    public bool IsInstalled => MarkedFolder() is { } folder && Paths.Equal(folder, install.Folder);

    /// <summary>Runs <c>post-install.bat</c> (it deletes itself when done) unless this install folder is already marked; writes the marker.</summary>
    public void Install()
    {
        if (IsInstalled) return;
        if (File.Exists(install.PostInstall)) RunPostInstall();
        Directory.CreateDirectory(data.Root);
        var marker = new JsonObject
        {
            ["installFolder"] = install.Folder,
            ["installedAt"] = DateTimeOffset.UtcNow.ToString("O"),
        };
        string tmp = data.InstalledMarker + ".tmp";
        File.WriteAllText(tmp, marker.ToJsonString());
        File.Move(tmp, data.InstalledMarker, overwrite: true);
    }

    void RunPostInstall()
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            WorkingDirectory = install.GitRoot,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("/d");
        psi.ArgumentList.Add("/c");
        psi.ArgumentList.Add(install.PostInstall);
        using var p = Process.Start(psi) ?? throw new SbxException("cannot run the Git bundle's post-install.bat");
        var stderr = p.StandardError.ReadToEndAsync();
        p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(TimeSpan.FromMinutes(5)))
        {
            p.Kill(entireProcessTree: true);
            throw new SbxException("the Git bundle's post-install.bat did not finish within 5 minutes");
        }
        if (p.ExitCode != 0)
            throw new SbxException($"the Git bundle's post-install.bat failed (exit {p.ExitCode}): {stderr.Result.Trim().Split('\n').FirstOrDefault()}");
    }

    string? MarkedFolder()
    {
        try { return JsonNode.Parse(File.ReadAllText(data.InstalledMarker))?["installFolder"]?.GetValue<string>(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
    }
}
