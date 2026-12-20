using System.Windows;
using System.Windows.Controls;
using OmniSync.App.ViewModels;

namespace OmniSync.App.Views;

public partial class HomeView : UserControl
{
    public HomeView() => InitializeComponent();

    private MainViewModel Model => (MainViewModel)DataContext;

    private async void OnSync(object sender, RoutedEventArgs e) => await Model.SyncAsync();

    private void OnHistory(object sender, RoutedEventArgs e) => Model.ShowHistory = !Model.ShowHistory;

    private async void OnPause(object sender, RoutedEventArgs e) => await Model.TogglePauseAsync();
}
