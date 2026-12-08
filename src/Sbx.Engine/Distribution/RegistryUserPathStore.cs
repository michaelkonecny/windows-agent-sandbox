using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Sbx.Engine;

/// <summary><c>HKCU\Environment\Path</c>, kept as <c>REG_EXPAND_SZ</c> so <c>%VAR%</c> entries keep expanding.</summary>
internal sealed class RegistryUserPathStore : IUserPathStore
{
    public static readonly RegistryUserPathStore Instance = new();

    public string? Read()
    {
        using var key = Registry.CurrentUser.OpenSubKey("Environment");
        return key?.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }

    public void Write(string value)
    {
        using (var key = Registry.CurrentUser.CreateSubKey("Environment"))
            key.SetValue("Path", value, RegistryValueKind.ExpandString);
        BroadcastEnvironmentChange();
    }

    /// <summary>Explorer re-reads the environment, so terminals opened afterwards see the new <c>PATH</c>.</summary>
    static void BroadcastEnvironmentChange()
    {
        const nint HWND_BROADCAST = 0xffff;
        const uint WM_SETTINGCHANGE = 0x001A, SMTO_ABORTIFHUNG = 0x0002;
        SendMessageTimeoutW(HWND_BROADCAST, WM_SETTINGCHANGE, 0, "Environment", SMTO_ABORTIFHUNG, 2000, out _);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern nint SendMessageTimeoutW(nint hWnd, uint msg, nuint wParam, string lParam, uint flags, uint timeout, out nuint result);
}
