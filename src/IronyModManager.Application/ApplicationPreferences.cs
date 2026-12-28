using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using IronyModManager.Localization;
using IronyModManager.Services.Common;

namespace IronyModManager.Application;

public enum AppearancePreference { Light, Dark, System }

public enum LocaleTransition { Changed, Unchanged, Unsupported, PersistenceFailed }

public sealed record LocaleSnapshot(string Locale, string[] SupportedLocales, string CatalogRevision);

/// <summary>The names that a merge gives to its mods and to its collection. Empty means the default names.</summary>
public sealed record MergeTemplates(string Mod, string Collection);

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
        return preferences.Save(stored);
    }

    // v1 shows each template under the label of the other one. Here every label shows and saves the text that it controls.
    // As in v1, a stored text without both parts has no effect and is read as empty.
    public MergeTemplates GetMergeTemplates()
    {
        var stored = preferences.Get();
        string Usable(string template) => HasBothParts(template) ? template : string.Empty;
        return new(Usable(stored.MergedCollectionNameTemplate), Usable(stored.MergeCollectionModNameTemplate));
    }

    // Null keeps a template, and an empty text returns to the default name.
    public bool SetMergeTemplates(string mod, string collection)
    {
        var stored = preferences.Get();
        var changed = false;
        if (mod != null && mod != (stored.MergedCollectionNameTemplate ?? string.Empty))
        {
            stored.MergedCollectionNameTemplate = mod;
            changed = true;
        }
        if (collection != null && collection != (stored.MergeCollectionModNameTemplate ?? string.Empty))
        {
            stored.MergeCollectionModNameTemplate = collection;
            changed = true;
        }
        return !changed || preferences.Save(stored);
    }

    // Another part in braces or a backslash would stop every later merge. A merged name has at most 256 characters, so
    // half of them stay free for the names that are filled in.
    public bool IsMergeTemplate(string template) => HasBothParts(template) && template.Length <= 128 && !template.Any(char.IsControl) &&
        template.Replace(Constants.MergeModTemplateFormat, "").Replace(Constants.MergeTemplateFormat, "").IndexOfAny(['{', '}', '\\']) < 0;

    private bool HasBothParts(string template) => template?.Contains(Constants.MergeModTemplateFormat) == true &&
        template.Contains(Constants.MergeTemplateFormat);

    /// <summary>Gets only the changed keys by action. An unreadable value counts as unchanged.</summary>
    public IReadOnlyDictionary<string, string> GetShortcuts() => ReadShortcuts(preferences.Get().Shortcuts);

    // Null returns an action to its default keys. The window knows the actions and which keys it can use.
    public bool SetShortcuts(IReadOnlyDictionary<string, string> changes, bool reset)
    {
        var stored = preferences.Get();
        var shortcuts = reset ? new SortedDictionary<string, string>(StringComparer.Ordinal) : ReadShortcuts(stored.Shortcuts);
        foreach (var (action, keys) in changes)
        {
            if (keys == null) shortcuts.Remove(action);
            else shortcuts[action] = keys;
        }
        var text = shortcuts.Count == 0 ? null : JsonSerializer.Serialize(shortcuts);
        if (text == stored.Shortcuts) return true;
        stored.Shortcuts = text;
        return preferences.Save(stored);
    }

    public bool IsShortcut(string action, string keys) => IsShortcutText(action) && (keys == null || IsShortcutText(keys));

    private SortedDictionary<string, string> ReadShortcuts(string text)
    {
        var shortcuts = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(text)) return shortcuts;
        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return shortcuts;
            foreach (var entry in document.RootElement.EnumerateObject())
            {
                if (entry.Value.ValueKind == JsonValueKind.String && entry.Value.GetString() is var keys &&
                    IsShortcutText(entry.Name) && IsShortcutText(keys)) shortcuts[entry.Name] = keys;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            shortcuts.Clear();
        }
        return shortcuts;
    }

    private bool IsShortcutText(string text) => text is { Length: > 0 and <= 64 } && text.All(c => c is > ' ' and <= '~');

    // The string overload also changes MathExpression.Culture. Game expression
    // parsing retains the culture configured by headless startup.
    private void ApplyLocale(string locale) => CurrentLocale.SetCurrent(CultureInfo.GetCultureInfo(locale));
}
