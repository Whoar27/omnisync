using System.Windows;

namespace OmniSync.App;

/// <summary>Preguntas y avisos con el aspecto y los colores de la aplicación.</summary>
public partial class Dialog : Window
{
    internal Dialog(Window? owner, string title, string message, string accept, bool cancellable)
    {
        InitializeComponent();
        Title = title; // La barra de la ventana ya dice qué se pregunta: no se repite dentro.
        Message.Text = message;
        AcceptButton.Content = accept;

        if (owner is { IsVisible: true })
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = true; // Sin ventana detrás, podría quedar tapado.
        }

        // En una pregunta, Intro por descuido no confirma: el foco empieza en Cancelar.
        if (cancellable)
        {
            Loaded += (_, _) => CancelButton.Focus();
        }
        else
        {
            CancelButton.Visibility = Visibility.Collapsed;
            AcceptButton.IsDefault = AcceptButton.IsCancel = true;
        }
    }

    public static bool Confirm(Window? owner, string title, string message, string accept) =>
        new Dialog(owner, title, message, accept, cancellable: true).ShowDialog() == true;

    public static void Inform(Window? owner, string title, string message) =>
        new Dialog(owner, title, message, "Entendido", cancellable: false).ShowDialog();

    /// <summary>Un texto largo para leer, más ancho y con desplazamiento.</summary>
    public static void Read(Window? owner, string title, string text) =>
        new Dialog(owner, title, text, "Cerrar", cancellable: false) { Width = 600 }.ShowDialog();

    private void OnAccept(object sender, RoutedEventArgs e) => DialogResult = true;
}
