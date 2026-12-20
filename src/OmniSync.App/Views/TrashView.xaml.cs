using System.Windows;
using System.Windows.Controls;
using OmniSync.App.ViewModels;

namespace OmniSync.App.Views;

public partial class TrashView : UserControl
{
    public TrashView() => InitializeComponent();

    private async void OnRestore(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        var row = (ActivityRow)button.DataContext;
        button.IsEnabled = false;
        button.Content = "Restaurando…";

        var (done, message) = await ((MainViewModel)DataContext).RestoreAsync(row.Entry);
        if (message.Length > 0)
        {
            Dialog.Inform(Window.GetWindow(this), done ? "Restaurado en parte" : "No se pudo restaurar", message);
        }

        if (!done)
        {
            button.IsEnabled = true;
            button.Content = "Restaurar";
        }
    }

    private void OnWindows(object sender, RoutedEventArgs e) => Shell.Open("shell:RecycleBinFolder");
}
