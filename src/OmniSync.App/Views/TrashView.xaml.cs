using System.Windows;
using System.Windows.Controls;
using OmniSync.Infrastructure.Engine;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using OmniSync.App.ViewModels;

namespace OmniSync.App.Views;

public partial class TrashView : UserControl
{
    public TrashView() => InitializeComponent();

    private MainViewModel Model => (MainViewModel)DataContext;

    private void OnUp(object sender, RoutedEventArgs e) => Model.TrashUp();

    private void OnEnter(object sender, RoutedEventArgs e) => Model.OpenTrash((ActivityRow)((FrameworkElement)sender).DataContext);

    private void OnOpen(object sender, MouseButtonEventArgs e)
    {
        // Solo el doble clic sobre una fila, no sobre sus botones.
        for (var element = e.OriginalSource as DependencyObject; element is not null and not ButtonBase;
             element = VisualTreeHelper.GetParent(element))
        {
            if (element is ListBoxItem { DataContext: ActivityRow row })
            {
                Model.OpenTrash(row);
                return;
            }
        }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && List.SelectedItem is ActivityRow row)
        {
            Model.OpenTrash(row);
        }
        else if (e.Key == Key.Back && Model.CanTrashUp)
        {
            Model.TrashUp();
        }
    }

    private async void OnEmpty(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        var window = Window.GetWindow(this);
        if (!Dialog.Confirm(window, "Vaciar papelera", EmptyQuestion(Model.TrashCount), "Borrar para siempre"))
        {
            return;
        }

        button.SetCurrentValue(IsEnabledProperty, false);
        var message = await Model.EmptyTrashAsync();
        button.SetCurrentValue(IsEnabledProperty, Model.CanEmptyTrash);
        if (message.Length > 0)
        {
            Dialog.Inform(window, "Vaciar papelera", message);
        }
    }

    internal static string EmptyQuestion(int files) =>
        $"Se borrará para siempre lo que aparece en esta Papelera ({files} {(files == 1 ? "archivo" : "archivos")}), "
        + "en OneDrive y en la Papelera de Windows de este equipo. No se podrá recuperar.\n\n"
        + "No se toca nada más de las papeleras de Windows ni de OneDrive.";

    private async void OnRestore(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        var row = (ActivityRow)button.DataContext;
        var window = Window.GetWindow(this);
        var (title, message) = Question(Model.PreviewRestore(row.Entry));
        if (!Dialog.Confirm(window, title, message, "Restaurar"))
        {
            return;
        }

        button.IsEnabled = false;
        button.Content = "Restaurando…";

        var (done, result) = await Model.RestoreAsync(row.Entry);
        if (result.Length > 0)
        {
            Dialog.Inform(window, done ? "Restaurado" : "No se pudo restaurar", result);
        }

        // La fila se reutiliza si sigue en la Papelera (una carpeta restaurada en parte).
        button.IsEnabled = true;
        button.Content = "Restaurar";
    }

    internal static (string Title, string Message) Question(RestorePreview preview)
    {
        var message = preview.IsFolder
            ? $"Se restaurará la carpeta «{preview.Name}» con todo su contenido ({preview.Files} {(preview.Files == 1 ? "archivo" : "archivos")}) en {preview.Location}."
            : $"«{preview.Name}» volverá a {preview.Location}.";
        if (preview.Parents > 0)
        {
            message += " También se recuperará la carpeta que lo contenía.";
        }

        if (preview.NewName is not null)
        {
            message += $"\n\nYa hay algo llamado «{preview.Name}» en esa ubicación. No se reemplaza: lo restaurado se llamará «{preview.NewName}».";
        }

        if (!preview.Synced)
        {
            message += "\n\nEsa carpeta ya no se sincroniza en este equipo: volverá a OneDrive, pero no se descargará aquí.";
        }

        return (preview.IsFolder ? "Restaurar carpeta" : "Restaurar archivo", message);
    }

    private void OnWindows(object sender, RoutedEventArgs e) => Shell.Open("shell:RecycleBinFolder");
}
