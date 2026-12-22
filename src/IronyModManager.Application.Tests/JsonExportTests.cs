using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.Mods;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Shared;
using IronyModManager.Storage.Common;
using Xunit;

namespace IronyModManager.Application.Tests;

public sealed partial class GameWorkspaceProfileTests
{
    // Captured before direct source discovery, when the list was read from irony-mod.
    // The game consumes only these absolute paths. {root} is the fixture folder.
    private const string ContentLoad = """
        {"enabledUGC":[],"disabledDLC":[],"enabledMods":[{"path":"{root}/custom/Custom Mod"},{"path":"{root}/workshop/222"},{"path":"{root}/data/mod/Šuma [1]"},{"path":"{root}/workshop/111"},{"path":"{root}/data/mod/group/nested"}]}
        """;
    private const string Playsets = """
        {"file_version":"1.0.0","playsets":[{"DLC":[],"isActive":true,"isAutomaticallySorted":false,"name":"IronyModManager","orderedListMods":[{"isEnabled":true,"path":"{root}/custom/Custom Mod/"},{"isEnabled":true,"path":"{root}/workshop/222/"},{"isEnabled":true,"path":"{root}/data/mod/Šuma [1]/"},{"isEnabled":true,"path":"{root}/workshop/111/"},{"isEnabled":true,"path":"{root}/data/mod/group/nested/"}]}]}
        """;

    [Theory]
    [InlineData(ModDescriptorType.JsonMetadata, "content_load.json", ContentLoad)]
    [InlineData(ModDescriptorType.JsonMetadataV2, "playsets.json", Playsets)]
    public async Task Json_export_is_identical_to_the_registration_based_output(ModDescriptorType type, string file, string expected)
    {
        var root = profile.FullName;
        var data = Directory.CreateDirectory(Path.Combine(root, "data")).FullName;
        var workshop = Directory.CreateDirectory(Path.Combine(root, "workshop")).FullName;
        var custom = Directory.CreateDirectory(Path.Combine(root, "custom")).FullName;
        Directory.CreateDirectory(Path.Combine(data, "irony-mod"));
        using var container = Open();
        // The launcher database of JsonMetadata games needs the mappings the host registers at startup.
        var orm = container.GetInstance<IModWriter>().GetType().Assembly.GetTypes().Single(t => typeof(PostStartup).IsAssignableFrom(t));
        ((PostStartup)Activator.CreateInstance(orm)).OnPostStartup();
        var storage = container.GetInstance<IStorageProvider>();
        var game = container.GetInstance<IGameType>();
        game.Name = "Fixture";
        game.Abrv = "test";
        game.UserDirectory = data;
        game.WorkshopDirectory = [workshop];
        game.ModDescriptorType = type;
        game.SupportedOperatingSystems = SupportedOperatingSystems.Windows | SupportedOperatingSystems.Linux | SupportedOperatingSystems.OSX;
        Assert.True(storage.RegisterGame(game));
        var prefs = storage.GetPreferences();
        prefs.Game = "Fixture";
        storage.SetPreferences(prefs);
        var games = container.GetInstance<IGameService>();
        var selected = games.GetSelected();
        selected.CustomModDirectory = custom;
        Assert.True(games.Save(selected));

        // The registrations v1 wrote. Direct discovery must neither need nor change them.
        var writer = container.GetInstance<IModWriter>();
        async Task<string> Add(string folder, string stem, string name)
        {
            Directory.CreateDirectory(Path.Combine(folder, ".metadata"));
            File.WriteAllText(Path.Combine(folder, ".metadata", "metadata.json"), $$"""{"name":"{{name}}","id":"","version":"1.0","supported_game_version":"1.*"}""");
            var mod = container.GetInstance<IMod>();
            mod.Name = name;
            mod.Version = "1.*";
            if (stem.StartsWith("ugc_", StringComparison.Ordinal))
            {
                mod.Source = ModSource.Steam;
                mod.RemoteId = long.Parse(stem[4..], System.Globalization.CultureInfo.InvariantCulture);
            }
            mod.FileName = folder.Replace('\\', '/');
            mod.DescriptorFile = $"irony-mod/{stem}.json";
            Assert.True(await writer.WriteDescriptorAsync(new ModWriterParameters
            {
                Mod = mod, RootDirectory = data, Path = mod.DescriptorFile, LockDescriptor = false,
                DescriptorType = type == ModDescriptorType.JsonMetadata ? DescriptorType.JsonMetadata : DescriptorType.JsonMetadataV2
            }, false));
            return mod.DescriptorFile;
        }
        string[] order =
        [
            await Add(Path.Combine(custom, "Custom Mod"), "Custom Mod", "C"),
            await Add(Path.Combine(workshop, "222"), "ugc_222", "Z"),
            await Add(Path.Combine(data, "mod", "Šuma [1]"), "Šuma [1]", "Local"),
            await Add(Path.Combine(workshop, "111"), "ugc_111", "A"),
            await Add(Path.Combine(data, "mod", "group", "nested"), "nested", "Nested")
        ];
        await Add(Path.Combine(workshop, "333"), "ugc_333", "Disabled");
        var registrations = Directory.GetFiles(Path.Combine(data, "irony-mod")).Order()
            .Select(f => (f, File.ReadAllText(f), File.GetLastWriteTimeUtc(f))).ToArray();

        var row = container.GetInstance<IModCollection>();
        row.Game = "Fixture";
        row.Name = "Order";
        row.IsSelected = true;
        row.Mods = order;
        Assert.True(storage.SetModCollections([row]));
        var ws = container.GetInstance<GameWorkspace>();
        ws.EnableReconciliation(root);
        var snapshot = await ws.InspectAsync("test", true, null, default);
        Assert.True(snapshot.Discovery.Authoritative, snapshot.LockReason);
        Assert.Equal(6, snapshot.Discovery.Total);
        var context = ws.ReadContext(null).Context;
        var page = ws.BrowseCollections(new(context.WorkspaceId, context.Stamp, "test", snapshot.Revision, null, null, 0, "", "order", false, 0, 80, []), null, default);
        Assert.Equal(["C", "Z", "Local", "A", "Nested"], page.Rows.Select(r => r.Name));
        var run = await ws.RunAsync(new(context.WorkspaceId, "test", page.Revision, snapshot.Revision, page.Inspection), null, root, "apply", null,
            () => { }, _ => { }, default);
        ws.StopSources();
        Assert.Equal("applied", run.Status);

        // Separators follow the platform; everything else must match exactly.
        var actual = File.ReadAllText(Path.Combine(data, file)).Replace("\\\\", "/").Replace(root.Replace('\\', '/'), "{root}");
        Assert.Equal(expected, actual);
        Assert.Equal(registrations, Directory.GetFiles(Path.Combine(data, "irony-mod")).Order()
            .Select(f => (f, File.ReadAllText(f), File.GetLastWriteTimeUtc(f))));
    }
}
