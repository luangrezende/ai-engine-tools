using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Avalonia.Markup.Xaml;

namespace AIEngineTools.Desktop.Localization;

// The English text is the key, so the code reads naturally and a missing translation falls back to English.
// Other languages are embedded JSON maps from English to the translation.
public static class Loc
{
    public const string English = "en";
    public const string Portuguese = "pt-BR";

    public static readonly IReadOnlyList<(string Code, string Name)> Languages = [(English, "English"), (Portuguese, "Português (Brasil)")];

    private static Dictionary<string, string> table = [];

    public static string Language { get; private set; } = English;

    public static CultureInfo Culture => CultureInfo.GetCultureInfo(Language);

    public static void Use(string? language)
    {
        Language = Languages.Any(l => l.Code == language) ? language! : English;
        table = Language == English ? [] : Load(Language);
    }

    public static string T(string text) => table.TryGetValue(text, out var translated) ? translated : text;

    public static string F(string format, params object?[] args) => string.Format(Culture, T(format), args);

    // Both forms are keys, so each language words its own plural: N(n, "1 session", "{0} sessions").
    public static string N(long count, string one, string many) => count == 1 ? T(one) : F(many, count);

    // Day/month order differs between the two languages; times stay 24-hour in both.
    public static string When(DateTimeOffset at) => at.ToString(Language == English ? "MMM d, HH:mm" : "dd/MM HH:mm", Culture);

    public static string Day(DateTimeOffset at) => at.ToString(Language == English ? "MMM d" : "dd/MM", Culture);

    public static Dictionary<string, string> Load(string language)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"AIEngineTools.Desktop.Localization.{language}.json")
            ?? throw new InvalidOperationException($"translation not embedded: {language}");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? [];
    }

    // System language decides the first run; afterwards the choice saved in Settings wins.
    public static string Default(string? saved) =>
        saved ?? (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pt" ? Portuguese : English);
}

// {l:T 'Add folder'} in XAML. Values are resolved once when the view is built; switching language rebuilds the window.
public sealed class T(string text) : MarkupExtension
{
    public string Text { get; } = text;

    public override object ProvideValue(IServiceProvider serviceProvider) => Loc.T(Text);
}
