using System.Windows;
using System.Windows.Controls;

namespace OmniSync.App.Views;

public partial class TrashView : UserControl
{
    public TrashView() => InitializeComponent();

    private void OnWindows(object sender, RoutedEventArgs e) => Shell.Open("shell:RecycleBinFolder");
}
