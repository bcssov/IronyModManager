using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Xunit;

namespace IronyModManager.Localization.Tests;

/// <summary>
/// Compares the shipped catalogs with the English one.
/// </summary>
public class CatalogTests
{
    private static readonly string Root = Path.Combine(AppContext.BaseDirectory, "Catalogs");

    private static string[] Names => Directory.GetFiles(Root, "*.json").Select(p => Path.GetFileNameWithoutExtension(p)).ToArray();

    public static TheoryData<string> Locales => new(Names);

    [Fact]
    public void All_languages_are_checked() => Names.Should().BeEquivalentTo("de", "en", "es", "fr", "hr", "ru", "zh");

    [Theory]
    [MemberData(nameof(Locales))]
    public void Every_language_has_the_same_keys(string locale) => Read(locale).Keys.Should().BeEquivalentTo(Read("en").Keys);

    [Theory]
    [MemberData(nameof(Locales))]
    public void Every_text_keeps_the_placeholders_and_line_breaks(string locale)
    {
        var english = Read("en");
        Read(locale).Where(p => Format(p.Value) != Format(english[p.Key])).Select(p => p.Key).Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Locales))]
    public void No_text_is_missing(string locale)
    {
        var english = Read("en");
        Read(locale).Where(p => string.IsNullOrWhiteSpace(p.Value) && !string.IsNullOrWhiteSpace(english[p.Key])).Select(p => p.Key).Should().BeEmpty();
    }

    // The order of the placeholders can differ between languages, their number cannot.
    private static string Format(string text) => string.Join(' ', Regex.Matches(text, @"\{[^{}]*\}|\r\n|\n").Select(p => p.Value).Order(StringComparer.Ordinal));

    private static Dictionary<string, string> Read(string locale)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, locale + ".json")));
        var texts = new Dictionary<string, string>();
        Add(document.RootElement, string.Empty);
        return texts;

        void Add(JsonElement node, string path)
        {
            foreach (var item in node.EnumerateObject())
            {
                if (item.Value.ValueKind == JsonValueKind.Object)
                {
                    Add(item.Value, path + item.Name + ".");
                }
                else
                {
                    texts.Add(path + item.Name, item.Value.GetString());
                }
            }
        }
    }
}
