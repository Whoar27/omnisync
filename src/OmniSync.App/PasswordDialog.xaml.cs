using System.Windows;
using System.Windows.Input;

namespace OmniSync.App;

/// <summary>Pide la contraseña actual y la nueva; si el cambio falla, lo dice sin cerrarse.</summary>
public partial class PasswordDialog : Window
{
    private readonly Func<string, string, Task<string?>> _change;

    internal PasswordDialog(Window? owner, Func<string, string, Task<string?>> change)
    {
        InitializeComponent();
        _change = change;
        if (owner is { IsVisible: true })
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = true;
        }

        Loaded += (_, _) => Current.Focus();
    }

    /// <param name="change">Devuelve el motivo si no se pudo cambiar, o null si se cambió.</param>
    /// <returns>Verdadero si se cambió.</returns>
    public static bool Ask(Window? owner, Func<string, string, Task<string?>> change) =>
        new PasswordDialog(owner, change).ShowDialog() == true;

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OnAccept(sender, e);
        }
    }

    private async void OnAccept(object sender, RoutedEventArgs e)
    {
        if (!AcceptButton.IsEnabled)
        {
            return;
        }

        if (Next.Password != Confirm.Password)
        {
            Show("Las dos contraseñas nuevas no coinciden.");
            return;
        }

        AcceptButton.IsEnabled = false;
        var problem = await _change(Current.Password, Next.Password);
        AcceptButton.IsEnabled = true;
        if (problem is null)
        {
            DialogResult = true;
            return;
        }

        Show(problem);
    }

    private void Show(string message)
    {
        Problem.Text = message;
        Problem.Visibility = Visibility.Visible;
    }
}
