using System.IO;
using System.Runtime.InteropServices;
using OmniSync.Infrastructure.Local;

namespace OmniSync.App;

/// <summary>Lo que hace falta al instalar y desinstalar la aplicación.</summary>
internal static class Installation
{
    /// <summary>
    /// Se llama al desinstalar, con la aplicación ya cerrada. Quita la entrada del Explorador y sus accesos directos.
    /// No toca los datos de la persona (<c>%LOCALAPPDATA%\OmniSync</c>) ni ningún archivo sincronizado.
    /// </summary>
    public static void BeforeUninstall()
    {
        try
        {
            new ExplorerNavigation(HubFolder(), Environment.ProcessPath ?? "").Remove();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or COMException
            or System.Security.SecurityException or InvalidOperationException)
        {
            // Si algo no se puede quitar, la desinstalación sigue: mejor un acceso de más que dejarla a medias.
        }
    }

    public static string HubFolder() => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OmniSync");
}
