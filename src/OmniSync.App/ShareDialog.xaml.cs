using System.IO;
using System.Windows;
using Microsoft.Win32;
using OmniSync.App.ViewModels;

namespace OmniSync.App;

/// <summary>Crear una carpeta compartida (con carpeta y nombre) o cambiar con quién se comparte.</summary>
public partial class ShareDialog : Window
{
    private readonly Func<string, string?> _check;
    private readonly List<PersonChoice> _people;
    private readonly bool _creating;

    private ShareDialog(Window? owner, string title, string accept, bool creating, IEnumerable<PersonChoice> people, Func<string, string?> check)
    {
        InitializeComponent();
        Title = title;
        AcceptButton.Content = accept;
        _creating = creating;
        _check = check;
        _people = [.. people];
        People.ItemsSource = _people;
        FolderPart.Visibility = creating ? Visibility.Visible : Visibility.Collapsed;
        NoPeople.Visibility = _people.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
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
    }

    public string Path { get; private set; } = "";

    public string ShareName { get; private set; } = "";

    public IReadOnlyList<string> Members => [.. _people.Where(p => p.Selected).Select(p => p.Name)];

    /// <returns>Null si se cancela.</returns>
    public static ShareDialog? Create(Window? owner, IEnumerable<string> people, Func<string, string?> check)
    {
        var dialog = new ShareDialog(owner, "Nueva carpeta compartida", "Compartir", true, people.Select(p => new PersonChoice(p, false)), check);
        return dialog.ShowDialog() == true ? dialog : null;
    }

    /// <returns>Null si se cancela.</returns>
    public static ShareDialog? Edit(Window? owner, IEnumerable<string> people, IEnumerable<string> current)
    {
        var selected = current.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var dialog = new ShareDialog(
            owner, "Quién tiene acceso", "Guardar", false, people.Select(p => new PersonChoice(p, selected.Contains(p))), _ => null);
        return dialog.ShowDialog() == true ? dialog : null;
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Carpeta para compartir" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        PathBox.Text = dialog.FolderName;
        if (NameBox.Text.Length == 0)
        {
            NameBox.Text = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(dialog.FolderName));
        }
    }

    private void OnAccept(object sender, RoutedEventArgs e)
    {
        if (_creating)
        {
            if (PathBox.Text.Length == 0 || !Directory.Exists(PathBox.Text))
            {
                Show("Elige la carpeta de este equipo que quieres compartir.");
                return;
            }

            if (_check(PathBox.Text) is { } problem)
            {
                Show(problem);
                return;
            }

            if (NameBox.Text.Trim().Length == 0)
            {
                Show("Escribe un nombre para la carpeta compartida.");
                return;
            }
        }

        Path = PathBox.Text;
        ShareName = NameBox.Text.Trim();
        DialogResult = true;
    }

    private void Show(string message)
    {
        Problem.Text = message;
        Problem.Visibility = Visibility.Visible;
    }
}
