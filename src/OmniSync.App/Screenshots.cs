#if DEBUG
using System.IO;
using System.Windows;
using OmniSync.App.Views;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OmniSync.App.Themes;
using OmniSync.App.ViewModels;
using OmniSync.Core.Sync;
using OmniSync.Infrastructure.Data;
using OmniSync.Infrastructure.Engine;

namespace OmniSync.App;

/// <summary>Imágenes de cada pantalla con datos de ejemplo, sin cuenta, red ni carpetas reales.</summary>
internal static class Screenshots
{
    public static void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        using var icon = App.LoadTrayIcon(); // Falla aquí si el icono no está o no se puede leer.
        using var model = new MainViewModel(null, null) { Person = "homero", AccountName = "cuenta@ejemplo.com" };
        model.People.Add("pedroperez");
        model.People.Add("whoar");
        model.RefreshPeopleView();
        model.Choices.Add(new FolderChoice("Escritorio", @"C:\Users\homero\Desktop", null, null));
        model.Choices.Add(new FolderChoice("Documentos", @"C:\Users\homero\Documents", null, null));
        model.Choices.Add(new FolderChoice(
            "Imágenes", @"C:\Users\homero\OneDrive\Pictures",
            "Ya la sincroniza OneDrive: si la marcas, se guardará dos veces.", null));

        static SyncFolder Folder(string name) => new(name, name, @"C:\Users\homero\" + name, name);
        model.Show(
        [
            new FolderStatus(Folder("Documentos"), FolderState.UpToDate, LastSync: new DateTimeOffset(2026, 1, 1, 10, 30, 0, TimeSpan.Zero)),
            new FolderStatus(
                Folder("Imágenes"), FolderState.NeedsConfirmation, "Hay 60 borrados esperando tu confirmación.",
                HeldDeletions: Enumerable.Range(1, 60).Select(i => $"vacaciones/foto-{i}.jpg").ToList()),
            new FolderStatus(Folder("Videos"), FolderState.Problem, "La carpeta no existe o el disco no está conectado."),
        ]);

        model.ShowActivity(
        [
            new ActivityEntry(DateTimeOffset.Now, "Documentos", OperationType.Upload, "informes/presupuesto 2026.xlsx"),
            new ActivityEntry(DateTimeOffset.Now, "Documentos", OperationType.Download, "notas.txt"),
            new ActivityEntry(DateTimeOffset.Now, "Documentos", OperationType.CreateRemoteFolder, "informes/2026/"),
            new ActivityEntry(DateTimeOffset.Now, "Documentos", OperationType.Upload, "contrato.pdf"),
            new ActivityEntry(DateTimeOffset.Now.AddDays(-2), "Imágenes", OperationType.RecycleRemote, "vacaciones/foto-borrosa.jpg", "id"),
        ]);

        model.ShowTransfer(new Transfer("Documentos", OperationType.Upload, "videos/archivo-prueba.bin", 42, 3, 12));

        model.ShowTrash(
        [
            new ActivityEntry(DateTimeOffset.Now.AddDays(-1), "Imágenes", OperationType.RecycleRemote, "vacaciones/", "id", 4),
            new ActivityEntry(DateTimeOffset.Now.AddDays(-1), "Imágenes", OperationType.RecycleRemote, "vacaciones/playa.jpg", "id", 3),
            new ActivityEntry(DateTimeOffset.Now.AddDays(-2), "Imágenes", OperationType.RecycleRemote, "vacaciones/foto-borrosa.jpg", "id", 2),
            new ActivityEntry(DateTimeOffset.Now.AddDays(-3), "Documentos", OperationType.RecycleLocal, "borrador.docx", "id", 1),
        ]);

        var flyout = new TrayFlyout(model, () => { }, () => { }) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -4000 };
        flyout.Show();
        flyout.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Write(flyout, Path.Combine(folder, "5-Bandeja.png"));
        // Windows no deja que un menú salga de la pantalla: para medirlo el panel tiene que estar dentro.
        (flyout.Left, flyout.Top) = (300, 200);
        flyout.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        var menu = flyout.OpenMenu();
        flyout.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        WriteElement(menu, Path.Combine(folder, "5-Menu.png"));
        var overflow = menu.PointToScreen(new Point(menu.ActualWidth, 0)).X
            - flyout.PointToScreen(new Point(flyout.ActualWidth, 0)).X;
        if (overflow > 0)
        {
            throw new InvalidOperationException($"El menú se sale {overflow} px por la derecha del panel.");
        }

        menu.IsOpen = false;

        var window = new MainWindow(model) { ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -4000 };
        window.Show();
        void Capture(string name)
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Write(window, Path.Combine(folder, name + ".png"));
        }

        model.AskPassword("homero", creating: true, resume: false);
        foreach (var step in new[] { Screen.SignIn, Screen.Person, Screen.Folders, Screen.Password })
        {
            model.Step = step;
            Capture($"{(int)step + 1}-{step}");
        }

        model.Step = Screen.Status;
        model.ShowStorage(3_900_000_000, 5_368_709_120);
        model.Browser.SetRoots([("Documentos", @"C:\Users\homero\Documentos"), ("Videos", @"C:\Users\homero\Videos")]);
        foreach (var section in Enum.GetValues<Section>())
        {
            model.Section = section;
            Capture($"6-{(int)section}-{section}");
        }

        model.Section = Section.Home;
        model.ShowHistory = true;
        Capture("6-5-Historial");
        model.ShowHistory = false;

        // Dentro de una carpeta de ejemplo, para ver la columna de estado.
        var sample = Directory.CreateTempSubdirectory("omnisync-capturas-");
        try
        {
            sample.CreateSubdirectory("2026");
            File.WriteAllText(Path.Combine(sample.FullName, "presupuesto.xlsx"), "ejemplo");
            File.WriteAllText(Path.Combine(sample.FullName, "notas nuevas.txt"), "ejemplo");
            model.SampleState = path => !path.StartsWith("notas", StringComparison.Ordinal);
            model.Section = Section.Files;
            model.Browser.SetRoots([("Documentos", sample.FullName)]);
            model.Browser.Open(model.Browser.Entries[0]);
            Capture("8-Archivos-dentro");
        }
        finally
        {
            sample.Delete(recursive: true);
        }

        var dialog = new Dialog(
            window, "Enviar a la Papelera",
            "«notas.txt» irá a la Papelera. Podrás restaurarlo desde la sección Papelera.",
            "Enviar", cancellable: true);
        dialog.Show();
        dialog.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Write(dialog, Path.Combine(folder, "9-Dialogo.png"));
        dialog.Close();

        var password = new PasswordDialog(window, (_, _) => Task.FromResult<string?>("La contraseña actual no es correcta."));
        password.Show();
        password.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Write(password, Path.Combine(folder, "9-Contrasena.png"));
        password.Close();

        model.Section = Section.Trash;
        model.OpenTrash(model.Trash.First(r => r.IsFolder));
        Capture("8-Papelera-dentro");
        model.TrashUp();

        var (title, question) = TrashView.Question(new RestorePreview("vacaciones", true, "Imágenes", 2, "vacaciones (restaurado)", 0, true));
        var restore = new Dialog(window, title, question, "Restaurar", cancellable: true);
        restore.Show();
        restore.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Write(restore, Path.Combine(folder, "9-Restaurar.png"));
        restore.Close();

        var empty = new Dialog(window, "Vaciar papelera", TrashView.EmptyQuestion(3), "Borrar definitivamente", cancellable: true);
        empty.Show();
        empty.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Write(empty, Path.Combine(folder, "9-Vaciar.png"));
        empty.Close();

        // Elegir un tema debe dejar marcado ese y ningún otro.
        model.Section = Section.Settings;
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        var themes = Descendants<RadioButton>(window).Where(r => r.GroupName == "Theme").ToList();
        foreach (var chosen in (int[])[2, 1, 0])
        {
            themes[chosen].IsChecked = true;
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            if (model.ThemeIndex != chosen || themes.FindIndex(r => r.IsChecked == true) != chosen
                || themes.Count(r => r.IsChecked == true) != 1)
            {
                throw new InvalidOperationException($"Se eligió el tema {chosen} y no quedó marcado.");
            }

            Capture($"9-Tema-{chosen}");
        }

        ThemeManager.Apply(AppTheme.Dark);
        foreach (var section in Enum.GetValues<Section>())
        {
            model.Section = section;
            Capture($"7-{(int)section}-{section}-oscuro");
        }

        var darkDialog = new Dialog(window, "Quitar carpeta", "La carpeta dejará de sincronizarse. No se borra ningún archivo.", "Quitar", cancellable: true);
        darkDialog.Show();
        darkDialog.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Write(darkDialog, Path.Combine(folder, "9-Dialogo-oscuro.png"));
        darkDialog.Close();
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent)
        where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var deeper in Descendants<T>(child))
            {
                yield return deeper;
            }
        }
    }

    private static void Write(Window window, string path)
    {
        WriteElement((FrameworkElement)VisualTreeHelper.GetChild(window, 0), path);
    }

    private static void WriteElement(FrameworkElement client, string path)
    {
        var image = new RenderTargetBitmap((int)client.ActualWidth, (int)client.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        image.Render(client);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
#endif
