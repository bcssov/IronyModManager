using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using IronyModManager.Localization.ResourceProviders;

namespace IronyModManager.Application;

/// <summary>Identifies the engine's bundled, authoritative localization catalog.</summary>
public sealed class ApplicationCatalog(IDefaultLocalizationResourceProvider resources)
{
    private readonly string[] locales = resources.GetAvailableLocales().Order(StringComparer.Ordinal).ToArray();
    private string revision;

    public string[] GetLocales() => [.. locales];

    public string FindLocale(string locale) =>
        Array.Find(locales, id => id.Equals(locale, StringComparison.OrdinalIgnoreCase));

    public string ResolveLegacyLocale(string locale)
    {
        var trimmed = locale?.Trim();
        var supported = FindLocale(trimmed);
        if (supported != null || string.IsNullOrEmpty(trimmed))
            return supported;

        try
        {
            return FindLocale(System.Globalization.CultureInfo.GetCultureInfo(trimmed).TwoLetterISOLanguageName);
        }
        catch (System.Globalization.CultureNotFoundException)
        {
            return null;
        }
    }

    public string Revision => revision ??= CalculateRevision();

    private string CalculateRevision()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var locale in locales)
        {
            var json = resources.ReadResource(locale).Replace("\r\n", "\n").Replace('\r', '\n');
            hash.AppendData(Encoding.UTF8.GetBytes($"{locale}\n{json}\n"));
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
