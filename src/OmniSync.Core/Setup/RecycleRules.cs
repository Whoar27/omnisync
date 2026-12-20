namespace OmniSync.Core.Setup;

/// <param name="Disabled">Windows está configurado para borrar sin pasar por la papelera.</param>
/// <param name="Capacity">Tamaño máximo de la papelera de esa unidad, en bytes.</param>
public sealed record RecycleSettings(bool Disabled, long Capacity);

public static class RecycleRules
{
    /// <summary>Solo se envía a la papelera lo que seguro se quedará en ella.</summary>
    public static bool Fits(RecycleSettings settings, long size)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return !settings.Disabled && size < settings.Capacity;
    }
}
