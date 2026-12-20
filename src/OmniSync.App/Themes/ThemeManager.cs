using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using OmniSync.Infrastructure.Engine;

namespace OmniSync.App.Themes;

/// <summary>Cambia los colores al vuelo y, en automático, sigue a Windows.</summary>
public static class ThemeManager
{
    private const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const int DarkTitleBar = 20;

    private static ResourceDictionary? _colors;
    private static AppTheme _theme;

    public static bool IsDark { get; private set; }

    public static void Start(Application application)
    {
        ArgumentNullException.ThrowIfNull(application);

        // Cada ventana nueva o que se vuelve a mostrar toma la barra de título del tema actual.
        EventManager.RegisterClassHandler(
            typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) => PaintTitleBar((Window)s)));
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.General && _theme == AppTheme.System)
            {
                application.Dispatcher.BeginInvoke(() => Apply(_theme));
            }
        };
    }

    public static void Apply(AppTheme theme)
    {
        _theme = theme;
        IsDark = theme == AppTheme.Dark || (theme == AppTheme.System && WindowsIsDark());

        // Los colores van primero; las pantallas los leen con DynamicResource y cambian solas.
        var colors = new ResourceDictionary
        {
            Source = new Uri($"/OmniSync;component/Themes/{(IsDark ? "Dark" : "Light")}.xaml", UriKind.Relative),
        };
        var merged = Application.Current.Resources.MergedDictionaries;
        if (_colors is not null)
        {
            merged.Remove(_colors);
        }

        merged.Insert(0, _colors = colors);
        foreach (Window window in Application.Current.Windows)
        {
            PaintTitleBar(window);
        }
    }

    private static bool WindowsIsDark()
    {
        using var key = Registry.CurrentUser.OpenSubKey(Personalize);
        return key?.GetValue("AppsUseLightTheme") is 0;
    }

    private static void PaintTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle != 0)
        {
            var dark = IsDark ? 1 : 0;
            _ = DwmSetWindowAttribute(handle, DarkTitleBar, ref dark, sizeof(int));
        }
    }

    [DllImport("dwmapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
