using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace OmniSync.Infrastructure.Local;

/// <summary>
/// La entrada «OmniSync» del panel izquierdo del Explorador de Windows. Abre una carpeta que solo contiene
/// accesos directos (.lnk) a las carpetas que se sincronizan: no mueve ni copia ningún archivo.
/// </summary>
/// <remarks>
/// Solo toca el registro del usuario actual, sin permisos de administrador. De la carpeta de accesos solo
/// se borran los .lnk que creó OmniSync, nunca otra cosa, y la carpeta solo si queda vacía.
/// </remarks>
/// <param name="hubFolder">La carpeta que abre la entrada.</param>
/// <param name="iconPath">Archivo del que sale el icono (la propia aplicación).</param>
/// <param name="registryBase">«Software» en uso real; las pruebas usan otro lugar para no tocar el Explorador.</param>
[SupportedOSPlatform("windows")]
public sealed class ExplorerNavigation(string hubFolder, string iconPath, string registryBase = "Software")
{
    /// <summary>Marca de los accesos directos propios, en su descripción.</summary>
    public const string Marker = "OmniSync";

    private const string Clsid = "{5D2A8C3E-6B1F-4E7A-9C40-1F8E2B7D3A65}";

    private string ClassKey => $@"{registryBase}\Classes\CLSID\{Clsid}";

    private string Explorer => $@"{registryBase}\Microsoft\Windows\CurrentVersion\Explorer";

    /// <summary>Deja la entrada y los accesos directos justo como piden las carpetas dadas.</summary>
    public void Apply(IEnumerable<(string Name, string Path)> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        var wanted = folders.ToList();
        if (wanted.Count == 0)
        {
            Remove();
            return;
        }

        Directory.CreateDirectory(hubFolder);
        SyncShortcuts(wanted);
        Register();
        Refresh();
    }

    /// <summary>Quita la entrada y los accesos directos propios. No toca ningún archivo de las carpetas.</summary>
    public void Remove()
    {
        Registry.CurrentUser.DeleteSubKeyTree(ClassKey, throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree($@"{Explorer}\Desktop\NameSpace\{Clsid}", throwOnMissingSubKey: false);
        using (var hidden = Registry.CurrentUser.OpenSubKey($@"{Explorer}\HideDesktopIcons\NewStartPanel", writable: true))
        {
            hidden?.DeleteValue(Clsid, throwOnMissingValue: false);
        }

        if (Directory.Exists(hubFolder))
        {
            foreach (var file in Directory.EnumerateFiles(hubFolder, "*.lnk").Where(IsOurs))
            {
                File.Delete(file);
            }

            if (!Directory.EnumerateFileSystemEntries(hubFolder).Any())
            {
                Directory.Delete(hubFolder);
            }
        }

        Refresh();
    }

    private void SyncShortcuts(List<(string Name, string Path)> wanted)
    {
        var names = wanted.Select(w => w.Name + ".lnk").ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(hubFolder, "*.lnk").Where(IsOurs))
        {
            if (!names.Contains(Path.GetFileName(file)))
            {
                File.Delete(file);
            }
        }

        foreach (var (name, target) in wanted)
        {
            var link = Path.Combine(hubFolder, name + ".lnk");
            if (File.Exists(link) && !IsOurs(link))
            {
                continue; // Un acceso directo que puso la persona: no se toca.
            }

            if (!File.Exists(link) || !string.Equals(Read(link).Target, target, StringComparison.OrdinalIgnoreCase))
            {
                Write(link, target);
            }
        }
    }

    private static bool IsOurs(string link) => Read(link).Description == Marker;

    private static (string Target, string Description) Read(string link)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        try
        {
            var shortcut = shell.CreateShortcut(link);
            return ((string)shortcut.TargetPath, (string)shortcut.Description);
        }
        catch (COMException)
        {
            return ("", ""); // Un archivo que no es un acceso directo válido no es nuestro.
        }
        finally
        {
            Marshal.FinalReleaseComObject(shell);
        }
    }

    private static void Write(string link, string target)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        try
        {
            var shortcut = shell.CreateShortcut(link);
            shortcut.TargetPath = target;
            shortcut.Description = Marker;
            shortcut.IconLocation = target + ",0";
            shortcut.Save();
        }
        finally
        {
            Marshal.FinalReleaseComObject(shell);
        }
    }

    private void Register()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(ClassKey))
        {
            key.SetValue("", "OmniSync");
            key.SetValue("System.IsPinnedToNameSpaceTree", 1, RegistryValueKind.DWord);
            key.SetValue("SortOrderIndex", 0x42, RegistryValueKind.DWord);
        }

        using (var key = Registry.CurrentUser.CreateSubKey(ClassKey + @"\DefaultIcon"))
        {
            key.SetValue("", iconPath + ",0");
        }

        using (var key = Registry.CurrentUser.CreateSubKey(ClassKey + @"\InProcServer32"))
        {
            key.SetValue("", @"%SystemRoot%\system32\shell32.dll", RegistryValueKind.ExpandString);
            key.SetValue("ThreadingModel", "Both");
        }

        using (var key = Registry.CurrentUser.CreateSubKey(ClassKey + @"\Instance"))
        {
            key.SetValue("CLSID", "{0E5AAE11-A475-4c5b-AB00-C66DE400274E}");
        }

        using (var key = Registry.CurrentUser.CreateSubKey(ClassKey + @"\Instance\InitPropertyBag"))
        {
            key.SetValue("Attributes", 0x11, RegistryValueKind.DWord);
            key.SetValue("TargetFolderPath", hubFolder);
        }

        using (var key = Registry.CurrentUser.CreateSubKey(ClassKey + @"\ShellFolder"))
        {
            key.SetValue("FolderValueFlags", 0x28, RegistryValueKind.DWord);
            key.SetValue("Attributes", unchecked((int)0xF080004D), RegistryValueKind.DWord);
        }

        using (var key = Registry.CurrentUser.CreateSubKey($@"{Explorer}\Desktop\NameSpace\{Clsid}"))
        {
            key.SetValue("", "OmniSync");
        }

        // Sin icono duplicado en el escritorio.
        using (var key = Registry.CurrentUser.CreateSubKey($@"{Explorer}\HideDesktopIcons\NewStartPanel"))
        {
            key.SetValue(Clsid, 1, RegistryValueKind.DWord);
        }
    }

    /// <summary>Avisa al Explorador para que redibuje su panel. Solo con el registro real.</summary>
    private void Refresh()
    {
        if (registryBase == "Software")
        {
            SHChangeNotify(0x08000000, 0, 0, 0); // SHCNE_ASSOCCHANGED
        }
    }

    [DllImport("shell32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);
}
