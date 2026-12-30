using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using IronyModManager.Models.Common;
using IronyModManager.Shared;
using Xunit;

namespace IronyModManager.Application.Tests;

// As in v1, Apply removes the registration of a patch whose folder is gone.
public sealed partial class GameWorkspaceProfileTests
{
    [Theory]
    [InlineData("own", false)]
    [InlineData("missing", true)]
    [InlineData("otherName", true)]
    [InlineData("otherFolder", true)]
    [InlineData("stillThere", true)]
    [InlineData("broken", true)]
    public async Task Apply_removes_only_the_leftover_registration_of_this_collection(string state, bool stays)
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        game.Add(game.Local, "one", "One");
        File.WriteAllText(Path.Combine(game.Local, "one.mod"), "name=\"One\"\npath=\"mod/one\"\n");
        MapLauncher(game);
        game.Collection(("mod/one.mod", Path.Combine(game.Local, "one")));
        var row = game.Storage.GetModCollections().Single();
        row.PatchModEnabled = true;
        Assert.True(game.Storage.SetModCollections([row]));
        game.Restart();
        var leaf = row.PatchDirectoryName;
        var other = CollectionPatchName();
        var files = new[] { leaf, other }.Select(n => Path.Combine(game.Local, n + ".mod")).ToArray();
        // Another collection has the same leftover. It is not touched.
        File.WriteAllText(files[1], Text(other, "mod/" + other));
        var elsewhere = Directory.CreateDirectory(Path.Combine(profile.FullName, "elsewhere", leaf)).FullName.Replace('\\', '/');
        var text = state switch
        {
            "own" => Text(leaf, Path.Combine(game.Local, leaf).Replace('\\', '/')),
            "otherName" => Text("Mine", "mod/" + leaf),
            "otherFolder" => Text(leaf, "mod/else"),
            "stillThere" => Text(leaf, elsewhere),
            "broken" => "name=",
            _ => null
        };
        if (text != null) File.WriteAllText(files[0], text);
        await game.Healthy();
        var run = await Apply(game);
        Assert.Equal("applied", run.Status);
        Assert.Equal(state == "own", run.PatchChanged);
        Assert.Equal(stays && text != null, File.Exists(files[0]));
        if (stays && text != null) Assert.Equal(text, File.ReadAllText(files[0]));
        Assert.Equal(Text(other, "mod/" + other), File.ReadAllText(files[1]));

        static string Text(string name, string path) => $"name=\"{name}\"\npath=\"{path}\"\n";
        static string CollectionPatchName() => "IronyModManager_" + Guid.NewGuid().ToString("N");
    }
}
