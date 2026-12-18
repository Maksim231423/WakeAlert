using System.ComponentModel;
using System.Globalization;
using System.Resources;

namespace WakeAlertApp.Services;

public sealed class LocalizationManager : INotifyPropertyChanged
{
    private const string PrefKey = "app_language";

    private readonly ResourceManager _resourceManager = new(
        "WakeAlertApp.Resources.Strings.AppResources",
        typeof(LocalizationManager).Assembly);

    private CultureInfo _currentCulture;

    public static LocalizationManager Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? LanguageChanged;

    private LocalizationManager()
    {
        var saved = Preferences.Default.Get(PrefKey, string.Empty);
        _currentCulture = ResolveCulture(saved);
    }

    public string CurrentLanguageCode => _currentCulture.TwoLetterISOLanguageName;

    public string this[string key] =>
        _resourceManager.GetString(key, _currentCulture) ?? key;

    public void SetLanguage(string languageCode)
    {
        _currentCulture = ResolveCulture(languageCode);
        Preferences.Default.Set(PrefKey, _currentCulture.TwoLetterISOLanguageName);

        CultureInfo.CurrentUICulture = _currentCulture;
        CultureInfo.DefaultThreadCurrentUICulture = _currentCulture;

        // null обновляет все привязки индексатора в XAML
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    private static CultureInfo ResolveCulture(string code)
    {
        var normalized = string.IsNullOrWhiteSpace(code)
            ? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName
            : code.Trim().ToLowerInvariant();

        return normalized switch
        {
            "ru" => new CultureInfo("ru"),
            "uk" => new CultureInfo("uk"),
            _ => new CultureInfo("en")
        };
    }
}