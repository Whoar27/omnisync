using System.Windows;
using System.Windows.Controls;
using OmniSync.App.ViewModels;

namespace OmniSync.App.Views;

public partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();

    private async void OnSignOut(object sender, RoutedEventArgs e)
    {
        if (!Dialog.Confirm(
                Window.GetWindow(this),
                "Cerrar sesión",
                "Dejarás de sincronizar y, para volver, tendrás que iniciar sesión y elegir de nuevo tus carpetas. No se borra ningún archivo, ni en este equipo ni en la nube.",
                "Cerrar sesión"))
        {
            return;
        }

        await ((MainViewModel)DataContext).SignOutAsync();
    }
}
