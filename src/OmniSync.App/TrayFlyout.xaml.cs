using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using OmniSync.App.ViewModels;

namespace OmniSync.App;

/// <summary>El panel que sale junto al reloj. Se oculta al pulsar fuera o con Escape.</summary>
public partial class TrayFlyout : Window
{
    private const int ReopenGuardMilliseconds = 300;

    private readonly MainViewModel _model;
    private readonly Action _openMain;
    private long _hiddenAt = long.MinValue / 2;

    public TrayFlyout(MainViewModel model, Action openMain)
    {
        InitializeComponent();
        DataContext = _model = model;
        _openMain = openMain;
        Deactivated += (_, _) => HideFlyout();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                HideFlyout();
            }
        };
    }

    public void Toggle()
    {
        // Pulsar el icono con el panel abierto primero lo desactiva: no hay que volver a abrirlo.
        if (IsVisible || Environment.TickCount64 - _hiddenAt < ReopenGuardMilliseconds)
        {
            HideFlyout();
            return;
        }

        var area = SystemParameters.WorkArea;
        Left = area.Right - Width - 8;
        Top = area.Bottom - Height - 8;
        Show();
        Activate();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        // Alt+F4 solo lo oculta; al salir de la aplicación se cierra sin preguntar.
        if (Application.Current.ShutdownMode == ShutdownMode.OnExplicitShutdown && IsVisible)
        {
            e.Cancel = true;
            HideFlyout();
        }

        base.OnClosing(e);
    }

    private void HideFlyout()
    {
        if (IsVisible)
        {
            _hiddenAt = Environment.TickCount64;
            Hide();
        }
    }

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        _openMain();
    }

    private async void OnSync(object sender, RoutedEventArgs e) => await _model.SyncAsync();

    private async void OnPause(object sender, RoutedEventArgs e) => await _model.TogglePauseAsync();
}
