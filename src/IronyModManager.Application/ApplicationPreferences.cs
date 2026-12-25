using System;
using System.Globalization;
using System.IO;
using IronyModManager.Localization;
using IronyModManager.Services.Common;

namespace IronyModManager.Application;

public enum AppearancePreference { Light, Dark, System }

public enum LocaleTransition { Changed, Unchanged, Unsupported, PersistenceFailed }

public sealed record LocaleSnapshot(string Locale, string[] SupportedLocales, string CatalogRevision);

public sealed record LocaleSelection(LocaleTransition Status, LocaleSnapshot State);

/// <summary>Applies durable application preferences within the host's serialized workflow.</summary>
public sealed class ApplicationPreferences(IPreferencesService preferences, ApplicationCatalog catalog)
{
    public void RestoreLocale()
    {
        ApplyLocale(catalog.ResolveLegacyLocale(preferences.Get().Locale) ?? Shared.Constants.DefaultAppCulture);
    }

    /// <summary>Reapplies the effective culture on the current execution context.</summary>
    public void ApplyThreadCulture() => ApplyLocale(CurrentLocale.CultureName);

    public LocaleSnapshot GetLocale() => new(CurrentLocale.CultureName, catalog.GetLocales(), catalog.Revision);

    public LocaleSelection SetLocale(string locale)
    {
        var selected = catalog.FindLocale(locale);
        if (selected == null)
            return new(LocaleTransition.Unsupported, GetLocale());

        var stored = preferences.Get();
        if (selected == stored.Locale && selected == CurrentLocale.CultureName)
            return new(LocaleTransition.Unchanged, GetLocale());

        stored.Locale = selected;
        try
        {
            if (!preferences.Save(stored))
                return new(LocaleTransition.PersistenceFailed, GetLocale());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new(LocaleTransition.PersistenceFailed, GetLocale());
        }

        ApplyLocale(selected);
        return new(LocaleTransition.Changed, GetLocale());
    }

    // Applies validated choices to the detached preferences of an unpublished profile.
    public bool ConfigureOnboarding(IronyModManager.Models.Common.IPreferences draft, string locale, string appearance)
    {
        var selected = catalog.FindLocale(locale);
        if (selected == null || appearance is not ("light" or "dark" or "system"))
            return false;

        draft.Locale = selected;
        draft.Appearance = appearance;
        return true;
    }

    public AppearancePreference? GetAppearance() => preferences.Get().Appearance switch
    {
        "light" => AppearancePreference.Light,
        "dark" => AppearancePreference.Dark,
        "system" => AppearancePreference.System,
        _ => null
    };

    public bool SetAppearance(AppearancePreference selection)
    {
        var value = selection switch
        {
            AppearancePreference.Light => "light",
            AppearancePreference.Dark => "dark",
            AppearancePreference.System => "system",
            _ => throw new ArgumentOutOfRangeException(nameof(selection))
        };
        var stored = preferences.Get();
        if (stored.Appearance == value)
            return true;
        stored.Appearance = value;
        try
        {
            return preferences.Save(stored);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // The string overload also changes MathExpression.Culture. Game expression
    // parsing retains the culture configured by headless startup.
    private void ApplyLocale(string locale) => CurrentLocale.SetCurrent(CultureInfo.GetCultureInfo(locale));
}
