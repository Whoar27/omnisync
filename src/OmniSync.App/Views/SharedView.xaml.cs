using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using OmniSync.App.ViewModels;

namespace OmniSync.App.Views;

public partial class SharedView : UserControl
{
    public SharedView() => InitializeComponent();

    private MainViewModel Model => (MainViewModel)DataContext;

    private static SharedRow Row(object sender) => (SharedRow)((FrameworkElement)sender).DataContext;

    private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && DataContext is MainViewModel model)
        {
            _ = model.LoadSharedAsync();
        }
    }

    private async void OnCreate(object sender, RoutedEventArgs e)
    {
        var people = await Model.OtherPeopleAsync();
        if (ShareDialog.Create(Window.GetWindow(this), people, Model.CheckFolder) is { } chosen)
        {
            await Model.CreateSharedAsync(chosen.Path, chosen.ShareName, chosen.Members);
        }
    }

    private async void OnJoin(object sender, RoutedEventArgs e)
    {
        var row = Row(sender);
        var dialog = new OpenFolderDialog { Title = "Carpeta de este equipo para «" + row.Name + "»" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
        {
            return;
        }

        if (Model.CheckFolder(dialog.FolderName) is { } problem)
        {
            Dialog.Inform(Window.GetWindow(this), "Compartidos", problem);
            return;
        }

        await Model.JoinSharedAsync(dialog.FolderName, row.Name);
    }

    private async void OnStop(object sender, RoutedEventArgs e)
    {
        var row = Row(sender);
        if (Dialog.Confirm(Window.GetWindow(this), "Dejar de sincronizar",
                $"«{row.Name}» dejará de sincronizarse en este equipo. No se borra ningún archivo, ni aquí ni para las demás personas.", "Dejar de sincronizar"))
        {
            await Model.StopSharedAsync(row.Name);
        }
    }

    private async void OnPeople(object sender, RoutedEventArgs e)
    {
        var row = Row(sender);
        var people = await Model.OtherPeopleAsync();
        if (ShareDialog.Edit(Window.GetWindow(this), people, row.Members) is { } chosen)
        {
            await Model.SetSharedMembersAsync(row.Name, chosen.Members);
        }
    }

    private async void OnLeave(object sender, RoutedEventArgs e)
    {
        var row = Row(sender);
        if (Dialog.Confirm(Window.GetWindow(this), "Salir de la carpeta",
                $"Dejarás de ver «{row.Name}» y de sincronizarla. Lo que ya tienes en este equipo se queda, y las demás personas siguen con ella.", "Salir"))
        {
            await Model.LeaveSharedAsync(row.Name);
        }
    }
}
