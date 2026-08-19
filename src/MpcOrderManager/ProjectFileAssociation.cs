using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace MpcOrderManager;

/// <summary>Registers the per-user Windows association for MPC Order Manager project files.</summary>
internal static class ProjectFileAssociation
{
    internal const string Extension = ".mpcproj";

    private const string ProgId = "MpcOrderManager.Project";
    private const uint ShcneAssocChanged = 0x08000000;
    private const uint ShcnfIdList = 0x0000;

    /// <summary>
    /// Adds this executable as the handler for <c>.mpcproj</c> files without requiring elevation.
    /// Windows keeps an existing user-selected default application, if there is one.
    /// </summary>
    internal static void RegisterForCurrentUser(string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);

        using var extensionKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{Extension}");
        extensionKey.SetValue(string.Empty, ProgId, RegistryValueKind.String);

        using var progIdKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgId}");
        progIdKey.SetValue(string.Empty, "MPC Order Manager project", RegistryValueKind.String);

        using var iconKey = progIdKey.CreateSubKey("DefaultIcon");
        iconKey.SetValue(string.Empty, $"\"{executablePath}\",0", RegistryValueKind.String);

        using var commandKey = progIdKey.CreateSubKey(@"shell\open\command");
        commandKey.SetValue(string.Empty, $"\"{executablePath}\" \"%1\"", RegistryValueKind.String);

        SHChangeNotify(ShcneAssocChanged, ShcnfIdList, IntPtr.Zero, IntPtr.Zero);
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(uint eventId, uint flags, IntPtr item1, IntPtr item2);
}
