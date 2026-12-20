using System.Windows;
using System.Windows.Controls;

namespace OmniSync.App.Views;

/// <summary>Los colores del tema pedido tienen prioridad sobre los de la aplicación.</summary>
public partial class ThemeSample : UserControl
{
    public ThemeSample() => InitializeComponent();

    /// <summary>"Light" o "Dark".</summary>
    public string Theme
    {
        set => Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri($"/OmniSync;component/Themes/{value}.xaml", UriKind.Relative),
        });
    }
}
