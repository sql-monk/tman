using Microsoft.Win32;

namespace TMan.Core;

/// <summary>View choices kept between launches: DWORD values in HKCU\Software\TMan.</summary>
internal static class Settings
{
    private const string KeyPath = @"Software\TMan"; // also removed by tools\install.ps1 -Uninstall

    /// <summary>Off in self-tests, so that they start from the defaults and leave the user's choices alone.</summary>
    public static bool Enabled { get; set; } = true;

    public static bool Get(string name)
    {
        if (!Enabled) return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
            return key?.GetValue(name) is int and not 0;
        }
        catch (Exception e) when (IsAccessError(e)) { return false; }
    }

    public static void Set(string name, bool value)
    {
        if (!Enabled) return;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
            key.SetValue(name, value ? 1 : 0, RegistryValueKind.DWord);
        }
        catch (Exception e) when (IsAccessError(e)) { } // the choice then lasts until exit
    }

    private static bool IsAccessError(Exception e) =>
        e is IOException or UnauthorizedAccessException or System.Security.SecurityException;
}
