using System.Windows;
using System.Windows.Controls;
using OmniSync.App.ViewModels;

namespace OmniSync.App.Views;

public partial class FolderCard : UserControl
{
    public FolderCard() => InitializeComponent();

    private MainViewModel Model => (MainViewModel)Window.GetWindow(this).DataContext;

    private string Id => ((FolderRow)DataContext).Id;

    private async void OnKeep(object sender, RoutedEventArgs e) => await Model.ResolveDeletionsAsync(Id, delete: false);

    private async void OnDelete(object sender, RoutedEventArgs e) => await Model.ResolveDeletionsAsync(Id, delete: true);

    private async void OnRemove(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(
            Window.GetWindow(this),
            "La carpeta dejará de sincronizarse. No se borra ningún archivo, ni en este equipo ni en OneDrive.",
            "Quitar carpeta",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Question,
            MessageBoxResult.Cancel);
        if (answer == MessageBoxResult.OK)
        {
            await Model.RemoveAsync(Id);
        }
    }
}
