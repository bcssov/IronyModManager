using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using Xunit;

namespace IronyModManager.Application.Tests;

// Several folders for one descriptor. v1 uses the copy in the first Workshop folder, else the first one it finds.
public sealed partial class GameWorkspaceProfileTests
{
    private static string Copy(string root, string leaf, string version = "1", string name = null)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, leaf)).FullName;
        File.WriteAllText(Path.Combine(folder, "descriptor.mod"), $"name=\"{name ?? leaf}\"\nversion=\"{version}\"\n");
        return folder;
    }

    private static string Registered(SourceGame game, string leaf) => File.ReadAllText(Path.Combine(game.Local, leaf + ".mod"));

    private static bool Uses(SourceGame game, string leaf, string folder) =>
        Registered(game, leaf).Replace('\\', '/').Contains(folder.Replace('\\', '/') + "\"", StringComparison.OrdinalIgnoreCase) ||
        Path.GetDirectoryName(folder) == game.Local && Registered(game, leaf).Contains($"path=\"mod/{Path.GetFileName(folder)}\"");

    private static async Task<ReloadReport> Reload(SourceGame game, string action = "check", string id = null)
    {
        await game.Healthy();
        var offer = game.Review(id).Reload;
        var plan = await game.Workspace.ReloadAsync(new(Guid.NewGuid(), offer.Ticket, action), null, false, _ => { }, default);
        if (plan.Status != "planned") return plan;
        var report = await game.Workspace.ReloadAsync(new(Guid.NewGuid(), plan.Confirmation.Value, action), null, true, _ => { }, default);
        await game.Healthy();
        return report;
    }

    private static void Named(ReloadReport report, string name, string used, params string[] ignored)
    {
        var note = Assert.Single(report.Note.Duplicates);
        Assert.Equal((name, used), (note.Name, note.Used));
        Assert.Equal(ignored, note.Ignored);
        Assert.Equal((null, 1), (report.Note.Reason, report.Note.DuplicateCount));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_first_workshop_folder_wins_and_other_mods_are_installed(bool registered)
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        var second = Directory.CreateDirectory(Path.Combine(profile.FullName, "a second workshop")).FullName;
        game.MoreWorkshops = [second];
        game.Restart();
        var first = Copy(game.Workshop, "123", name: "Twice");
        var other = Copy(second, "123", "2", "Twice");
        for (var i = 0; i < 40; i++) Copy(i % 2 == 0 ? game.Local : second, i % 2 == 0 ? "new" + i : (1000 + i).ToString());
        // A valid descriptor keeps its copy, also from the second folder.
        if (registered) File.WriteAllText(Path.Combine(game.Local, "ugc_123.mod"), $"name=\"Twice\"\nversion=\"2\"\npath=\"{other.Replace('\\', '/')}\"\nremote_file_id=\"123\"\n");

        var report = await Reload(game);

        Assert.Equal("complete", report.Status);
        Assert.Equal(registered ? 40 : 41, report.Created);
        Assert.Equal(41, game.Installed().Length);
        Named(report, "Twice", registered ? other : first, registered ? first : other);
        Assert.True(Uses(game, "ugc_123", registered ? other : first));

        // Neither the check nor the descriptors move to the other copy later.
        var files = Contents(game.Local);
        for (var i = 0; i < 2; i++)
        {
            report = await Reload(game);
            Assert.Equal(("complete", 0, 0), (report.Status, report.Created, report.Updated));
            Named(report, "Twice", registered ? other : first, registered ? first : other);
            Assert.Equal(files, Contents(game.Local));
        }
    }

    [Theory]
    [InlineData("none")]
    [InlineData("data")]
    [InlineData("custom")]
    [InlineData("gone")]
    [InlineData("elsewhere")]
    public async Task A_valid_descriptor_keeps_its_copy_of_the_data_and_custom_folder(string existing)
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        var data = Copy(game.Local, "same");
        var custom = Copy(game.Custom, "same", "2");
        var elsewhere = Copy(Path.Combine(profile.FullName, "elsewhere"), "same", "3");
        var target = existing switch { "custom" => custom, "gone" => Path.Combine(profile.FullName, "gone"), "elsewhere" => elsewhere, _ => data };
        if (existing != "none") File.WriteAllText(Path.Combine(game.Local, "same.mod"), $"name=\"same\"\npath=\"{target.Replace('\\', '/')}\"\n");
        var (used, ignored) = existing == "custom" ? (custom, data) : (data, custom);

        // Check New Mods, Delete And Reload for one mod and for all of them.
        foreach (var action in new[] { "check", "reload", "reloadAll", "check" })
        {
            await game.Healthy();
            var report = await Reload(game, action, action == "reload" ? Assert.Single(game.Installed()).Id : null);
            Assert.Equal("complete", report.Status);
            Named(report, "same", used, existing == "elsewhere" && action == "check" && report.Updated == 1 ? [ignored, elsewhere] : [ignored]);
            Assert.True(Uses(game, "same", used));
            Assert.Equal(existing == "custom" ? "2" : "1", System.Text.RegularExpressions.Regex.Match(Registered(game, "same"), "\\bversion=\"(.*)\"").Groups[1].Value);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_refresh_before_launch_installs_everything_and_names_the_duplicate(bool protect)
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        var data = Copy(game.Local, "same");
        var custom = Copy(game.Custom, "same", "2");
        Copy(game.Local, "alone");
        AddDlc(game);
        game.Collection();
        var selected = game.Game;
        selected.RefreshDescriptors = true;
        Assert.True(game.Get<IGameService>().Save(selected));
        Assert.Equal("complete", (await Reload(game)).Status);
        if (protect)
        {
            Copy(game.Local, "taken");
            File.WriteAllText(Path.Combine(game.Local, "taken.mod"), "name=\"IronyModManager_Order\"\npath=\"mod/IronyModManager_Order\"\n");
        }

        await game.Healthy();
        var before = Contents(game.Local);
        var page = game.Page();
        // The launcher files cannot be written here, so nothing starts.
        var launch = await game.Workspace.RunAsync(new(page.WorkspaceId, "test", page.Revision, game.Scan, page.Inspection), null,
            profile.FullName, "launch", null, () => throw new InvalidOperationException(), _ => { }, default);

        Assert.Equal(before, Contents(game.Local));
        Assert.NotEqual("descriptors", launch.Status);
        var note = Assert.Single(launch.Note.Duplicates);
        Assert.Equal(("same", data, custom), (note.Name, note.Used, Assert.Single(note.Ignored)));
        Assert.Equal(protect ? ("taken", "protected") : (null, null), (launch.Note.Problem, launch.Note.Reason));
    }

    [Fact]
    public async Task A_descriptor_of_a_patch_stays_and_only_that_mod_is_refused()
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        Copy(game.Local, "taken");
        File.WriteAllText(Path.Combine(game.Local, "taken.mod"), "name=\"IronyModManager_Order\"\npath=\"mod/IronyModManager_Order\"\n");
        Copy(game.Local, "alone");
        await game.Healthy();
        var before = Registered(game, "taken");
        var report = await Reload(game);
        Assert.Equal(("complete", 1, "taken", "protected"), (report.Status, report.Created, report.Note.Problem, report.Note.Reason));
        Assert.Equal(before, Registered(game, "taken"));
        Assert.True(Uses(game, "alone", Path.Combine(game.Local, "alone")));
    }

    // A mod that cannot be added is named, and the others are added (#130).
    [Fact]
    public async Task A_mod_that_cannot_be_added_is_named_and_does_not_stop_the_others()
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        await game.Healthy();
        Copy(game.Local, "one");
        Copy(game.Local, "linked");
        // Its descriptor name is taken by a folder, which must not be replaced.
        Directory.CreateDirectory(Path.Combine(game.Local, "one.mod"));
        var report = await Reload(game);
        Assert.Equal(("complete", 1), (report.Status, report.Created));
        var left = Assert.Single(report.Note.Skipped);
        Assert.Equal("one", left.Name);
        Assert.Contains(left.Reason, new[] { "blocked", "access" });
        Assert.True(File.Exists(Path.Combine(game.Local, "linked.mod")));
    }

    // As in v1, a damaged descriptor is written again. Only the descriptor of a patch is protected.
    [Theory]
    [InlineData("", true)]
    [InlineData("\r\n\n  \n", true)]
    [InlineData("\0\u0001}{ ?? = \"", true)]
    [InlineData("name=\"IronyModManager_Order\"\npath=\"mod/IronyModManager_Order\"\n", false)]
    public async Task A_damaged_descriptor_is_replaced_and_a_patch_is_not(string content, bool replaced)
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        var folder = Copy(game.Local, "taken");
        Copy(game.Local, "alone");
        var file = Path.Combine(game.Local, "taken.mod");
        File.WriteAllText(file, content);
        File.SetAttributes(file, FileAttributes.ReadOnly);

        var report = await Reload(game);

        Assert.Equal(("complete", 1, replaced ? 1 : 0), (report.Status, report.Created, report.Updated));
        Assert.Equal(replaced ? null : "protected", report.Note?.Reason);
        Assert.Equal(replaced ? ["alone", "taken"] : ["alone"], game.Installed().Select(r => r.Name).Order());
        if (replaced) Assert.True(Uses(game, "taken", folder));
        else Assert.Equal(content, File.ReadAllText(file));
        var files = Contents(game.Local);
        report = await Reload(game);
        Assert.Equal(("complete", 0, 0), (report.Status, report.Created, report.Updated));
        Assert.Equal(files, Contents(game.Local));
        File.SetAttributes(file, FileAttributes.Normal);
    }
}
