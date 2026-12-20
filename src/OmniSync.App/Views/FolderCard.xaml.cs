using System.Windows;
using System.Windows.Controls;
using OmniSync.App.ViewModels;

namespace OmniSync.App.Views;

public partial class FolderCard : UserControl
{
    public FolderCard() => InitializeComponent();

    private MainViewModel Model => (MainViewModel)Window.GetWindow(this).DataContext;

    private string Id => ((FolderRow)DataContext).Id;

    private void OnOpen(object sender, RoutedEventArgs e) => Shell.Open(((FolderRow)DataContext).Path);

    private async void OnKeep(object sender, RoutedEventArgs e) => await Model.ResolveDeletionsAsync(Id, delete: false);

    private async void OnDelete(object sender, RoutedEventArgs e) => await Model.ResolveDeletionsAsync(Id, delete: true);

    private async void OnRemove(object sender, RoutedEventArgs e)
    {
        if (Dialog.Confirm(
            Window.GetWindow(this),
            "Quitar carpeta",
            "La carpeta dejará de sincronizarse. No se borra ningún archivo.",
            "Quitar"))
        {
            await Model.RemoveAsync(Id);
        }
    }
}
