using System.ComponentModel;
using System.Globalization;
using System.Resources;

namespace ConsoleModeSwitcher.Localization;

public sealed class Localizer : INotifyPropertyChanged
{
    private static readonly ResourceManager Resources =
        new("ConsoleModeSwitcher.Localization.Strings", typeof(Localizer).Assembly);

    private CultureInfo _culture = CultureInfo.CurrentUICulture;

    public static Localizer Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? LanguageChanged;

    public string this[string key] => Resources.GetString(key, _culture) ?? key;

    public string Language { get; private set; } = "system";

    public CultureInfo Culture => _culture;

    public void SetLanguage(string? setting)
    {
        var normalized = Normalize(setting);
        var culture = ResolveCulture(normalized);

        Language = normalized;
        _culture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentUICulture = culture;

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    public static string Normalize(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "ru" => "ru",
        "en" => "en",
        _ => "system",
    };

    public static string Get(string key) => Instance[key];

    public static string Format(string key, params object?[] args) =>
        string.Format(Instance.Culture, Instance[key], args);

    private static CultureInfo ResolveCulture(string setting)
    {
        if (setting == "ru")
        {
            return new CultureInfo("ru");
        }

        if (setting == "en")
        {
            return new CultureInfo("en");
        }

        return string.Equals(
            CultureInfo.InstalledUICulture.TwoLetterISOLanguageName,
            "ru",
            StringComparison.OrdinalIgnoreCase)
            ? new CultureInfo("ru")
            : new CultureInfo("en");
    }
}
