using System.IO;
using System.Text.RegularExpressions;

namespace OmniSync.App;

/// <summary>
/// Para desarrollar: <c>--perfil 2</c> abre otra instancia con sus propios datos (cuenta, configuración y
/// base), para probar dos personas o equipos en un mismo PC. Sin el argumento, todo sigue como siempre.
/// </summary>
internal static class AppProfile
{
    /// <summary>El nombre del perfil, o null en el uso normal.</summary>
    public static string? Name { get; private set; }

    public static string Suffix => Name is null ? "" : " (perfil " + Name + ")";

    public static string InstanceSuffix => Name is null ? "" : "." + Name;

    public static void Start(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var at = Array.IndexOf(args, "--perfil");
        if (at >= 0 && at + 1 < args.Length && Regex.IsMatch(args[at + 1], "^[A-Za-z0-9]{1,12}$", RegexOptions.None, TimeSpan.FromSeconds(1)))
        {
            Name = args[at + 1];
        }
    }

    public static string DataFolder() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OmniSync" + (Name is null ? "" : "-perfil-" + Name));
}
