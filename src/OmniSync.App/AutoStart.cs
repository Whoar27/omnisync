using Microsoft.Win32;

namespace OmniSync.App;

/// <summary>Arranque con Windows, solo para este usuario.</summary>
internal static class AutoStart
{
    public const string BackgroundArgument = "--segundo-plano";

    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Value = "OmniSync";

    public static bool Enabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            return key?.GetValue(Value) is string;
        }

        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(Key);
            if (value)
            {
                key.SetValue(Value, $"\"{Environment.ProcessPath}\" {BackgroundArgument}");
            }
            else
            {
                key.DeleteValue(Value, throwOnMissingValue: false);
            }
        }
    }
}
