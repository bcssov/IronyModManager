using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using IronyModManager.Localization;
using IronyModManager.Localization.ResourceProviders;
using IronyModManager.Models;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using Moq;
using Xunit;

namespace IronyModManager.Application.Tests;

[CollectionDefinition("Application culture", DisableParallelization = true)]
public sealed class ApplicationCultureCollection;

[Collection("Application culture")]
public sealed class ApplicationPreferencesTests : IDisposable
{
    private readonly CultureInfo previous = CurrentLocale.CurrentCulture ?? CultureInfo.CurrentCulture;
    private readonly Mock<IPreferencesService> store = new();
    private readonly ApplicationCatalog catalog = new(new FixtureCatalog());

    // The merge formats an accepted text. The result must be exactly the text with both parts filled in.
    [Theory]
    [InlineData("{Name} {Merged}")]
    [InlineData("{Merged}{Name}{Name}")]
    [InlineData("{Name}/{Merged} \"quoted\" #")]
    [InlineData("{Name} {Merged} : | , ( ) $ %")]
    public void Accepted_merge_templates_are_filled_in_literally(string template)
    {
        var preferences = new ApplicationPreferences(store.Object, catalog);
        Assert.True(preferences.IsMergeTemplate(template));
        Assert.Equal(template.Replace("{Name}", "Original").Replace("{Merged}", "(Merged)"),
            IronyModManager.Shared.IronyFormatter.Format(template, new { Name = "Original", Merged = "(Merged)" }));
    }

    [Fact]
    public void Restores_supported_legacy_region_and_does_not_save_or_change_game_language()
    {
        store.Setup(service => service.Get()).Returns(new Preferences { Locale = "de-DE", ConflictSolverLanguages = ["l_english"] });
        var preferences = new ApplicationPreferences(store.Object, catalog);
        preferences.RestoreLocale();
        Assert.Equal("de", preferences.GetLocale().Locale);
        Assert.Equal("de", CultureInfo.CurrentUICulture.Name);
        Assert.Equal(["de", "en", "hr"], preferences.GetLocale().SupportedLocales);
        store.Verify(service => service.Save(It.IsAny<IPreferences>()), Times.Never);
    }

    [Theory]
    [InlineData(true, false, LocaleTransition.Changed, "hr")]
    [InlineData(false, false, LocaleTransition.PersistenceFailed, "en")]
    [InlineData(false, true, LocaleTransition.PersistenceFailed, "en")]
    public void Applies_only_after_accepted_save(bool accepted, bool throws, LocaleTransition status, string locale)
    {
        var stored = new Preferences { Locale = "en", Appearance = "dark", ConflictSolverLanguages = ["l_french"], ConflictSolverLanguagesSet = true };
        store.Setup(service => service.Get()).Returns(stored);
        store.Setup(service => service.Save(stored)).Returns(() =>
        {
            Assert.Equal("en", CultureInfo.CurrentUICulture.Name);
            Assert.Equal("hr", stored.Locale);
            Assert.Equal("dark", stored.Appearance);
            Assert.Equal(["l_french"], stored.ConflictSolverLanguages);
            Assert.True(stored.ConflictSolverLanguagesSet);
            return throws ? throw new IOException("Fixture failure") : accepted;
        });
        var preferences = new ApplicationPreferences(store.Object, catalog);
        preferences.RestoreLocale();

        var result = preferences.SetLocale("HR");

        Assert.Equal(status, result.Status);
        Assert.Equal(locale, result.State.Locale);
        Assert.Equal(locale, CultureInfo.CurrentUICulture.Name);
        store.Verify(service => service.Save(stored), Times.Once);
    }

    [Theory]
    [InlineData(null, LocaleTransition.Unsupported)]
    [InlineData("ja", LocaleTransition.Unsupported)]
    [InlineData("EN", LocaleTransition.Unchanged)]
    public void Unsupported_and_unchanged_requests_leave_preferences_untouched(string locale, LocaleTransition status)
    {
        store.Setup(service => service.Get()).Returns(new Preferences { Locale = "en" });
        var preferences = new ApplicationPreferences(store.Object, catalog);
        preferences.RestoreLocale();

        Assert.Equal(status, preferences.SetLocale(locale).Status);
        Assert.Equal("en", preferences.GetLocale().Locale);
        store.Verify(service => service.Save(It.IsAny<IPreferences>()), Times.Never);
    }

    [Theory]
    [InlineData(AppearancePreference.Light, "light")]
    [InlineData(AppearancePreference.Dark, "dark")]
    [InlineData(AppearancePreference.System, "system")]
    public void Stores_only_the_semantic_appearance_preference(AppearancePreference selection, string encoded)
    {
        var stored = new Preferences { Locale = "hr", Theme = "FluentDark" };
        store.Setup(service => service.Get()).Returns(stored);
        store.Setup(service => service.Save(stored)).Returns(true);
        var preferences = new ApplicationPreferences(store.Object, catalog);

        Assert.Null(preferences.GetAppearance());
        Assert.True(preferences.SetAppearance(selection));
        Assert.Equal(encoded, stored.Appearance);
        Assert.Equal(selection, preferences.GetAppearance());
        Assert.Equal("FluentDark", stored.Theme);
        Assert.Equal("hr", stored.Locale);
    }

    [Fact]
    public void Shortcuts_store_only_changes_and_return_to_the_default()
    {
        var stored = new Preferences { Locale = "hr" };
        store.Setup(service => service.Get()).Returns(stored);
        store.Setup(service => service.Save(stored)).Returns(true);
        var preferences = new ApplicationPreferences(store.Object, catalog);

        Assert.Empty(preferences.GetShortcuts());
        Assert.True(preferences.SetShortcuts(new Dictionary<string, string> { ["undo"] = "Ctrl+U", ["moveUp"] = "F7" }, false));
        Assert.Equal("{\"moveUp\":\"F7\",\"undo\":\"Ctrl\\u002BU\"}", stored.Shortcuts);
        Assert.Equal(new Dictionary<string, string> { ["moveUp"] = "F7", ["undo"] = "Ctrl+U" }, preferences.GetShortcuts());
        Assert.True(preferences.SetShortcuts(new Dictionary<string, string> { ["undo"] = null }, false));
        Assert.Equal(new Dictionary<string, string> { ["moveUp"] = "F7" }, preferences.GetShortcuts());
        store.Invocations.Clear();
        Assert.True(preferences.SetShortcuts(new Dictionary<string, string> { ["moveUp"] = "F7" }, false));
        store.Verify(service => service.Save(It.IsAny<IPreferences>()), Times.Never);
        Assert.True(preferences.SetShortcuts(new Dictionary<string, string>(), true));
        Assert.Null(stored.Shortcuts);
        Assert.Equal("hr", stored.Locale);
    }

    [Theory]
    [InlineData("not json", "")]
    [InlineData("[\"undo\"]", "")]
    [InlineData("{\"undo\":", "")]
    [InlineData("{\"undo\":5,\"redo\":null,\"moveUp\":{},\"\":\"F6\",\"moveDown\":\"\",\"moveToTop\":\"F7\"}", "moveToTop=F7")]
    [InlineData("{\"from.a.newer.version\":\"F9\"}", "from.a.newer.version=F9")]
    public void Damaged_shortcuts_count_as_unchanged_and_all_can_be_reset(string text, string expected)
    {
        var stored = new Preferences { Shortcuts = text };
        store.Setup(service => service.Get()).Returns(stored);
        store.Setup(service => service.Save(stored)).Returns(true);
        var preferences = new ApplicationPreferences(store.Object, catalog);

        Assert.Equal(expected, string.Join(",", preferences.GetShortcuts().Select(entry => entry.Key + "=" + entry.Value)));
        Assert.True(preferences.SetShortcuts(new Dictionary<string, string>(), true));
        Assert.Null(stored.Shortcuts);
    }

    public void Dispose() => CurrentLocale.SetCurrent(previous);

    private sealed class FixtureCatalog : IDefaultLocalizationResourceProvider
    {
        public string RootPath => string.Empty;

        public IEnumerable<string> GetAvailableLocales() => ["hr", "en", "de"];

        public string ReadResource(string locale) => "{}\n";
    }
}
