using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using OmniSync.App.ViewModels;

namespace OmniSync.App;

/// <summary>El panel que sale junto al reloj. Se oculta al pulsar fuera o con Escape.</summary>
public partial class TrayFlyout : Window
{
    private const int ReopenGuardMilliseconds = 300;

    private readonly MainViewModel _model;
    private readonly Action _openMain;
    private readonly Action _quit;
    private long _hiddenAt = long.MinValue / 2;

    public TrayFlyout(MainViewModel model, Action openMain, Action quit)
    {
        InitializeComponent();
        DataContext = _model = model;

        // El menú se alinea con el borde derecho del engranaje y se abre hacia dentro del panel.
        Menu.Placement = PlacementMode.Custom;
        Menu.CustomPopupPlacementCallback = (popup, target, _) =>
            [new CustomPopupPlacement(new Point(target.Width - popup.Width, target.Height), PopupPrimaryAxis.Horizontal)];
        _openMain = openMain;
        _quit = quit;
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

    private void OnGear(object sender, RoutedEventArgs e) => OpenMenu();

    /// <summary>El menú del engranaje.</summary>
    internal System.Windows.Controls.ContextMenu OpenMenu()
    {
        HistoryItem.Header = _model.FlyoutHistory ? "Ver solo lo reciente" : "Ver historial";
        HistoryItem.Tag = _model.FlyoutHistory ? "\uE72B" : "\uE81C";
        PauseItem.Header = _model.Paused ? "Reanudar sincronización" : "Pausar sincronización";
        PauseItem.Tag = _model.Paused ? "\uE768" : "\uE769";
        Menu.PlacementTarget = Gear;
        Menu.IsOpen = true;
        return Menu;
    }

    private void OnSettings(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        _model.Section = Section.Settings;
        _openMain();
    }

    private void OnQuit(object sender, RoutedEventArgs e) => _quit();

    private void OnHistory(object sender, RoutedEventArgs e) => _model.FlyoutHistory = !_model.FlyoutHistory;

    private async void OnSync(object sender, RoutedEventArgs e) => await _model.SyncAsync();

    private async void OnPause(object sender, RoutedEventArgs e) => await _model.TogglePauseAsync();
}
