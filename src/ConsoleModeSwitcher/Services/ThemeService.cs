using Avalonia.Styling;

namespace ConsoleModeSwitcher.Services;

public static class ThemeService
{
    public static string Normalize(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "light" => "light",
        "dark" => "dark",
        _ => "system",
    };

    public static ThemeVariant ToVariant(string? value) => Normalize(value) switch
    {
        "light" => ThemeVariant.Light,
        "dark" => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };

    public static void Apply(string? value)
    {
        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeVariant = ToVariant(value);
        }
    }

    public static bool IsDarkEffective() =>
        Application.Current?.ActualThemeVariant == ThemeVariant.Dark;
}
