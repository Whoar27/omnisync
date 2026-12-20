using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using OmniSync.App.ViewModels;

namespace OmniSync.App.Views;

public partial class FilesView : UserControl
{
    public FilesView() => InitializeComponent();

    private FileBrowser Browser => ((MainViewModel)DataContext).Browser;

    private void OpenSelected()
    {
        if (List.SelectedItem is FileEntry entry)
        {
            Browser.Open(entry);
        }
    }

    private void OnOpen(object sender, MouseButtonEventArgs e)
    {
        // Un doble clic sobre el botón de borrar o el encabezado no abre nada.
        for (var element = e.OriginalSource as DependencyObject; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is ListBoxItem)
            {
                OpenSelected();
                return;
            }

            if (element is ButtonBase)
            {
                return;
            }
        }
    }

    private void OnDelete(object sender, RoutedEventArgs e) => Delete((FileEntry)((FrameworkElement)sender).DataContext);

    private void Delete(FileEntry entry)
    {
        var what = entry.IsFolder ? $"La carpeta «{entry.Name}» y todo su contenido irán" : $"«{entry.Name}» irá";
        var answer = MessageBox.Show(
            Window.GetWindow(this),
            what + " a la Papelera de reciclaje de este equipo. Al sincronizar, la copia de OneDrive irá a la papelera de OneDrive.",
            "Enviar a la Papelera",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Question,
            MessageBoxResult.Cancel);
        if (answer == MessageBoxResult.OK && !Browser.Delete(entry))
        {
            MessageBox.Show(
                Window.GetWindow(this),
                "No se pudo enviar a la Papelera: puede estar en uso, o la papelera está desactivada o no tiene sitio. No se ha borrado.",
                "Enviar a la Papelera",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OpenSelected();
        }
        else if (e.Key == Key.Delete && Browser.CanGoUp && List.SelectedItem is FileEntry entry)
        {
            Delete(entry);
        }
    }

    private void OnUp(object sender, RoutedEventArgs e) => Browser.Up();

    private void OnExplorer(object sender, RoutedEventArgs e) => Browser.OpenInExplorer();
}
