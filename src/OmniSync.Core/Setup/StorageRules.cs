namespace OmniSync.Core.Setup;

public enum StorageLevel
{
    Normal,
    Warning,
    Full,
}

/// <summary>Cuándo avisar de que el almacenamiento se está llenando.</summary>
public static class StorageRules
{
    public const double WarningPercent = 70;
    public const double FullPercent = 90;

    public static double Percent(long used, long total) =>
        total <= 0 ? 0 : Math.Clamp(used * 100.0 / total, 0, 100);

    public static StorageLevel Level(double percent) =>
        percent >= FullPercent ? StorageLevel.Full
        : percent >= WarningPercent ? StorageLevel.Warning
        : StorageLevel.Normal;
}
