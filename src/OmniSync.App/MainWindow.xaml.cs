using System.Windows;
using System.Windows.Controls.Primitives;
using OmniSync.App.ViewModels;

namespace OmniSync.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _model;

    public MainWindow(MainViewModel model)
    {
        InitializeComponent();
        DataContext = _model = model;
        Title += AppProfile.Suffix;
    }

    private void OnSection(object sender, RoutedEventArgs e) =>
        _model.Section = Enum.Parse<Section>((string)((ButtonBase)sender).CommandParameter);
}
