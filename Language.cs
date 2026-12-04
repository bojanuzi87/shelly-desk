using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Markup;

namespace ShellyDesk;

internal static class Lang
{
    private static readonly string PreferenceFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShellyDesk", "language");

    private static readonly Lazy<Dictionary<string, string[]>> Catalog = new(() =>
    {
        using var stream = typeof(Lang).Assembly.GetManifestResourceStream("ShellyDesk.Translations.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string[]>>(stream) ?? new();
    });

    internal static string Current { get; private set; } = "sr-Latn-RS";
    internal static CultureInfo Culture => CultureInfo.GetCultureInfo(Current);

    internal static bool Load(string? path = null)
    {
        try
        {
            var stored = File.ReadAllText(path ?? PreferenceFile).Trim();
            if (stored is "sr-Latn-RS" or "en-GB" or "de-DE")
            {
                Current = stored;
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return false;
    }

    internal static void Save(string language, string? path = null)
    {
        language = Recognise(language);
        path ??= PreferenceFile;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, language);
        Current = language;
    }

    private static string Recognise(string language) => language is "en-GB" or "de-DE" ? language : "sr-Latn-RS";

    internal static string T(string source) => Translate(source, Current);

    internal static string Translate(string source, string language)
    {
        var index = language == "en-GB" ? 0 : language == "de-DE" ? 1 : -1;
        return index >= 0 && Catalog.Value.TryGetValue(source, out var alternatives) ? alternatives[index] : source;
    }

    internal static string F(FormattableString source) =>
        string.Format(Culture, T(source.Format), source.GetArguments());
}

[MarkupExtensionReturnType(typeof(string))]
public sealed class UiExtension(string text) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => Lang.T(text);
}
