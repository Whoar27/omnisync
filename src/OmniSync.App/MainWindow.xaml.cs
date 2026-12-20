using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using OmniSync.App.ViewModels;

namespace OmniSync.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _model;

    public MainWindow(MainViewModel model)
    {
        InitializeComponent();
        DataContext = _model = model;
    }

    private static string Id(object sender) => (string)((FrameworkElement)sender).Tag;

    private async void OnSignIn(object sender, RoutedEventArgs e) => await _model.SignInAsync();

    private async void OnSignOut(object sender, RoutedEventArgs e) => await _model.SignOutAsync();

    private async void OnPerson(object sender, RoutedEventArgs e) => await _model.ChoosePersonAsync(Id(sender));

    private async void OnNewPerson(object sender, RoutedEventArgs e) => await _model.ChoosePersonAsync(NewPerson.Text);

    private async void OnNewPersonKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            await _model.ChoosePersonAsync(NewPerson.Text);
        }
    }

    private async void OnConfirmFolders(object sender, RoutedEventArgs e) => await _model.ConfirmChoicesAsync();

    private async void OnSync(object sender, RoutedEventArgs e) => await _model.SyncAsync();

    private async void OnPause(object sender, RoutedEventArgs e) => await _model.TogglePauseAsync();

    private async void OnKeep(object sender, RoutedEventArgs e) => await _model.ResolveDeletionsAsync(Id(sender), delete: false);

    private async void OnDelete(object sender, RoutedEventArgs e) => await _model.ResolveDeletionsAsync(Id(sender), delete: true);

    private void OnAddFolders(object sender, RoutedEventArgs e) => _model.ShowChoices();

    private void OnPickFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Carpeta para sincronizar" };
        if (dialog.ShowDialog(this) == true)
        {
            _model.AddChoice(dialog.FolderName);
        }
    }

    private async void OnRemove(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(
            this,
            "La carpeta dejará de sincronizarse. No se borra ningún archivo, ni en este equipo ni en OneDrive.",
            "Quitar carpeta",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Question,
            MessageBoxResult.Cancel);
        if (answer == MessageBoxResult.OK)
        {
            await _model.RemoveAsync(Id(sender));
        }
    }
}
