using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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

    private void OnOpen(object sender, MouseButtonEventArgs e) => OpenSelected();

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OpenSelected();
        }
    }

    private void OnUp(object sender, RoutedEventArgs e) => Browser.Up();

    private void OnExplorer(object sender, RoutedEventArgs e) => Browser.OpenInExplorer();
}
