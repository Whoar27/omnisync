using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using OmniSync.Core.Setup;

namespace OmniSync.Infrastructure.Execution;

/// <summary>Cómo está configurada la Papelera de Windows en una unidad. Solo lee.</summary>
public static class WindowsRecycleSettings
{
    private const string Policies = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
    private const string Volumes = @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\";

    public static RecycleSettings Read(string driveRoot)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new RecycleSettings(Disabled: true, Capacity: 0);
        }

        var disabled = IsSet(Registry.CurrentUser, Policies, "NoRecycleFiles")
            || IsSet(Registry.LocalMachine, Policies, "NoRecycleFiles");

        // Sin ajuste propio se supone un 5 % de la unidad, menos de lo que Windows reserva.
        var capacity = new DriveInfo(driveRoot).TotalSize / 20;

        var name = new char[64];
        if (GetVolumeNameForVolumeMountPointW(driveRoot, name, name.Length))
        {
            // \\?\Volume{guid}\ → {guid}
            var volume = new string(name);
            var start = volume.IndexOf('{', StringComparison.Ordinal);
            var end = volume.IndexOf('}', StringComparison.Ordinal);
            if (start >= 0 && end > start)
            {
                using var key = Registry.CurrentUser.OpenSubKey(Volumes + volume[start..(end + 1)]);
                disabled |= key?.GetValue("NukeOnDelete") is int nuke && nuke != 0;
                if (key?.GetValue("MaxCapacity") is int megabytes)
                {
                    capacity = (uint)megabytes * 1024L * 1024L;
                }
            }
        }

        return new RecycleSettings(disabled, capacity);
    }

    [SupportedOSPlatform("windows")]
    private static bool IsSet(RegistryKey hive, string path, string name)
    {
        using var key = hive.OpenSubKey(path);
        return key?.GetValue(name) is int value && value != 0;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, [Out] char[] volumeName, int length);
}
