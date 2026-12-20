using System.ComponentModel;
using System.Diagnostics;

namespace OmniSync.App;

/// <summary>Abre una carpeta, un archivo o una página con lo que Windows tenga asociado.</summary>
internal static class Shell
{
    public static void Open(string target)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception error) when (error is Win32Exception or System.IO.FileNotFoundException)
        {
            System.Windows.MessageBox.Show(error.Message, "No se pudo abrir");
        }
    }
}
