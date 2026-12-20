using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using OmniSync.Core.Sync;

namespace OmniSync.Infrastructure.Execution;

/// <summary>
/// El temporal de una descarga. Su nombre depende del contenido que se espera, así que un intento
/// posterior lo encuentra y continúa, y una versión distinta empieza otro.
/// </summary>
public static partial class PartialDownload
{
    private const string Suffix = ".omnisync-part";

    public static string PathFor(string target, FileContent content)
    {
        var key = SHA256.HashData(Encoding.UTF8.GetBytes($"{content.Size}:{content.Hash}"));
        return $"{target}.{Convert.ToHexString(key, 0, 8)}{Suffix}";
    }

    /// <summary>Quita los intentos de otras versiones del mismo archivo.</summary>
    public static void RemoveOtherVersions(string target, string keep)
    {
        var name = Path.GetFileName(target);
        foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(target)!, "*" + Suffix))
        {
            var match = Ours().Match(Path.GetFileName(file));
            if (match.Success && string.Equals(match.Groups[1].Value, name, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(file, keep, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(file);
            }
        }
    }

    /// <summary>
    /// Borra los temporales que ya no tienen dueño. Solo se llama cuando no queda nada por descargar.
    /// </summary>
    public static void RemoveLeftovers(string root)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        foreach (var file in Directory.EnumerateFiles(root, "*" + Suffix, options))
        {
            if (Ours().IsMatch(Path.GetFileName(file)))
            {
                File.Delete(file);
            }
        }
    }

    // Solo los nombres que crea OmniSync.
    [GeneratedRegex(@"^(.+)\.([0-9A-F]{16}|[0-9]+)\.omnisync-part$")]
    private static partial Regex Ours();
}
