using System.ComponentModel;
using System.Globalization;
using System.Text.Json;

namespace GoodbyeAhmet.Mobile.Services;

/// <summary>Texts of the interface. Bindings to the indexer follow language changes.</summary>
public sealed class LocalizationService : INotifyPropertyChanged
{
    public sealed record Language(string Name, string Code)
    {
        public override string ToString() => Name;
    }

    public static IReadOnlyList<Language> Languages { get; } =
    [
        new("English", "en-US"), new("Türkçe", "tr-TR"), new("Deutsch", "de-DE"), new("Ελληνικά", "el-GR"), new("Español", "es-ES"),
        new("Français", "fr-FR"), new("Português", "pt-PT"), new("Русский", "ru-RU"), new("中文(简体)", "zh-CN"), new("中文(繁體)", "zh-TW"),
    ];

    public static LocalizationService Instance { get; } = new();

    private Dictionary<string, string> _strings = [];
    private Dictionary<string, string> _english = [];

    public event PropertyChangedEventHandler? PropertyChanged;

    public string this[string key] => _strings.GetValueOrDefault(key) ?? _english.GetValueOrDefault(key) ?? key;

    public string Get(string key, params object[] args) => string.Format(this[key], args);

    public void Load(string code)
    {
        if (_english.Count == 0) _english = Read("en-US");
        _strings = code == "en-US" ? _english : Read(code);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }

    /// <summary>The supported language closest to the phone's own.</summary>
    public static string Match(CultureInfo culture)
    {
        if (culture.TwoLetterISOLanguageName == "zh")
            return culture.Name.Contains("Hant") || culture.Name is "zh-TW" or "zh-HK" or "zh-MO" ? "zh-TW" : "zh-CN";
        return Languages.FirstOrDefault(l => l.Code[..2] == culture.TwoLetterISOLanguageName)?.Code ?? "en-US";
    }

    private static Dictionary<string, string> Read(string code)
    {
        try
        {
            using var stream = FileSystem.OpenAppPackageFileAsync($"{code}.json").GetAwaiter().GetResult();
            return JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? [];
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            Log.Write($"Language {code} could not be loaded: {e.Message}");
            return [];
        }
    }
}
