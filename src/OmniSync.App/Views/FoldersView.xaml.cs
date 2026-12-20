using System.Windows;
using System.Windows.Controls;
using OmniSync.App.ViewModels;

namespace OmniSync.App.Views;

public partial class FoldersView : UserControl
{
    public FoldersView() => InitializeComponent();

    private void OnAdd(object sender, RoutedEventArgs e) => ((MainViewModel)DataContext).ShowChoices();
}
