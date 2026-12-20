using System.Windows;
using System.Windows.Controls;
using OmniSync.App.ViewModels;

namespace OmniSync.App.Views;

public partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();

    private void OnChangePassword(object sender, RoutedEventArgs e)
    {
        var model = (MainViewModel)DataContext;
        var window = Window.GetWindow(this);
        if (PasswordDialog.Ask(window, model.ChangePasswordAsync))
        {
            Dialog.Inform(window, "Contraseña cambiada", "Desde ahora se pedirá la contraseña nueva al elegir tu nombre en un equipo.");
        }
    }

    private void OnPolicy(object sender, RoutedEventArgs e)
    {
        var (title, text) = Policies.Get((string)((FrameworkElement)sender).Tag);
        Dialog.Read(Window.GetWindow(this), title, text);
    }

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
