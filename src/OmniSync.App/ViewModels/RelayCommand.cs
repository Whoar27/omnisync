using System.Windows.Input;

namespace OmniSync.App.ViewModels;

internal sealed class RelayCommand(Action run, Func<bool> can) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => can();

    public void Execute(object? parameter) => run();
}
