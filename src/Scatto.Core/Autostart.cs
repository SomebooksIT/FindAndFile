using Microsoft.Win32;

namespace Scatto.Core;

/// <summary>L'avvio insieme a Windows, solo per questo utente e solo se lo chiede.</summary>
public sealed class Autostart(string executable, string key = @"Software\Microsoft\Windows\CurrentVersion\Run")
{
    public const string Hidden = "--nascosto";
    const string Name = "FindAndFile";

    string Command => $"\"{executable}\" {Hidden}";

    public bool IsOn
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(key);
            return string.Equals(run?.GetValue(Name) as string, Command, StringComparison.OrdinalIgnoreCase);
        }
        set
        {
            using var run = Registry.CurrentUser.CreateSubKey(key);
            if (value) run.SetValue(Name, Command);
            else run.DeleteValue(Name, throwOnMissingValue: false);
        }
    }
}
