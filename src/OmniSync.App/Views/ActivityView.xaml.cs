using System.Windows;
using System.Windows.Controls;
using OmniSync.App.ViewModels;

namespace OmniSync.App.Views;

public partial class ActivityView : UserControl
{
    public ActivityView() => InitializeComponent();

    private async void OnSync(object sender, RoutedEventArgs e) => await ((MainViewModel)DataContext).SyncAsync();
}
