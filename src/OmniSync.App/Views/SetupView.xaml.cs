using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using OmniSync.App.ViewModels;

namespace OmniSync.App.Views;

/// <summary>Los pasos antes de empezar: iniciar sesión, decir quién eres y elegir carpetas.</summary>
public partial class SetupView : UserControl
{
    public SetupView() => InitializeComponent();

    private MainViewModel Model => (MainViewModel)DataContext;

    private async void OnSignIn(object sender, RoutedEventArgs e) => await Model.SignInAsync();

    private async void OnPerson(object sender, RoutedEventArgs e) =>
        await Model.ChoosePersonAsync((string)((FrameworkElement)sender).Tag);

    private async void OnNewPerson(object sender, RoutedEventArgs e) => await Model.ChoosePersonAsync(NewPerson.Text);

    private async void OnNewPersonKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            await Model.ChoosePersonAsync(NewPerson.Text);
        }
    }

    private async void OnConfirmFolders(object sender, RoutedEventArgs e) => await Model.ConfirmChoicesAsync();

    private void OnCancel(object sender, RoutedEventArgs e) => Model.CancelChoices();

    private void OnPickFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Carpeta para sincronizar" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            Model.AddChoice(dialog.FolderName);
        }
    }
}
