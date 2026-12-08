using IronyModManager.Application;

namespace IronyModManager.Headless.Migration;

internal sealed record MappedPreferences(string Locale, string LocaleStatus, string Appearance, string AppearanceStatus);

internal sealed class ProfilePreferenceMapper(ApplicationCatalog catalog)
{
    public MappedPreferences Map(LegacyPreferences source)
    {
        var locale = catalog.ResolveLegacyLocale(source?.Locale);
        var appearance = source?.Theme?.Trim().ToUpperInvariant() switch
        {
            "LIGHT" or "FLUENTLIGHT" or "MATERIALLIGHT" => "light",
            "DARK" or "FLUENTDARK" or "MATERIALDARK" => "dark",
            _ => null
        };
        return new(locale, Status(source?.Locale, locale), appearance, Status(source?.Theme, appearance));
    }

    private string Status(string original, string mapped) =>
        mapped != null ? "mapped" : string.IsNullOrWhiteSpace(original) ? "missing" : "unsupported";
}
