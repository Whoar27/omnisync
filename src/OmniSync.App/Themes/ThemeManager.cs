using System.Windows;

namespace OmniSync.App.Themes;

/// <summary>Hoy solo existe el tema claro. El oscuro y el automático se añaden aquí.</summary>
public static class ThemeManager
{
    public static void ApplyLight(ResourceDictionary resources)
    {
        ArgumentNullException.ThrowIfNull(resources);

        // Los colores van primero; las pantallas los leen con DynamicResource y cambian al vuelo.
        resources.MergedDictionaries.Insert(0, new ResourceDictionary { Source = Uri("Light") });
    }

    private static Uri Uri(string name) => new($"/OmniSync;component/Themes/{name}.xaml", UriKind.Relative);
}
