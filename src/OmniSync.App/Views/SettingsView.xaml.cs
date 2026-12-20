using System.Windows;
using System.Windows.Controls;
using OmniSync.App.ViewModels;

namespace OmniSync.App.Views;

public partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();

    private async void OnSignOut(object sender, RoutedEventArgs e) => await ((MainViewModel)DataContext).SignOutAsync();
}
