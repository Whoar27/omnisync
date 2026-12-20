using System.ComponentModel;
using System.Globalization;
using OmniSync.Infrastructure.Engine;

namespace OmniSync.App.ViewModels;

/// <summary>Una carpeta de Windows que se ofrece al configurar.</summary>
public sealed class FolderChoice(string name, string path, string? warning, string? problem) : INotifyPropertyChanged
{
    private bool _selected = warning is null && problem is null;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name { get; } = name;

    public string Path { get; } = path;

    public string Note { get; } = problem ?? warning ?? "";

    public bool Allowed { get; } = problem is null;

    public bool Selected
    {
        get => _selected;
        set
        {
            _selected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
        }
    }
}

/// <summary>Una carpeta sincronizada tal como se muestra.</summary>
public sealed class FolderRow(FolderStatus status)
{
    private const int ShownDeletions = 8;

    public string Id => status.Folder.Id;

    public string Name => status.Folder.Name;

    public string Path => status.Folder.LocalPath;

    public FolderState State => status.State;

    public string StateText => status.State switch
    {
        FolderState.Syncing => "Sincronizando… " + status.Detail,
        FolderState.UpToDate => "Al día · " + status.LastSync?.ToString("t", CultureInfo.CurrentCulture)
            + (status.Detail is null ? "" : " · " + status.Detail)
            + (status.Detail == "Sin cambios" && status.LastChange is not null ? " · lo último: " + status.LastChange : ""),
        FolderState.NeedsConfirmation => "Espera tu decisión",
        FolderState.Problem => "Necesita atención",
        _ => "Pendiente",
    };

    /// <summary>Lo que se está haciendo ahora mismo; vacío si no se sincroniza.</summary>
    public string Current => status.State == FolderState.Syncing ? $"{Name}: {status.Detail}" : "";

    public string Message => status.Message ?? "";

    public bool HasMessage => Message.Length > 0;

    public bool NeedsConfirmation => status.State == FolderState.NeedsConfirmation;

    public string HeldText
    {
        get
        {
            var held = status.HeldDeletions ?? [];
            var lines = held.Take(ShownDeletions).Select(p => "• " + p);
            var rest = held.Count > ShownDeletions ? $"\n… y {held.Count - ShownDeletions} más" : "";
            return string.Join('\n', lines) + rest;
        }
    }
}
