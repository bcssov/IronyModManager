using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using Jot.Storage;
using IronyModManager.Shared;
using Xunit;

namespace IronyModManager.Storage.Tests;

public sealed class ProfileCompatibilityTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("irony-profile-guard-").FullName;

    [Theory]
    [InlineData("{\"identity\":\"irony-v2\",\"schema\":2,\"items\":[]}")]
    [InlineData("{\"identity\":\"irony-v2\",\"schema\":3,\"items\":[]}")]
    [InlineData("{\"identity\":\"irony-v2\",\"schema\":99}")]
    [InlineData("{\"identity\":\"irony-v2\"}")]
    [InlineData("{\"identity\":\"irony-v2\",\"schema\":{} }")]
    [InlineData("{\"identity\":\"irony-v2\",")]
    [InlineData("{\"identity\":\"other\",\"identity\":\"irony-v2\",\"identity\":\"other\"}")]
    public void RefusesRecognizedProfileAndPreservesBothFiles(string content)
    {
        var main = CurrentPath();
        var temporary = main + ".tmp";
        File.WriteAllText(main, content);
        File.WriteAllText(temporary, "[]");
        var store = OpenStore();

        Assert.Throws<IncompatibleProfileException>(() => store.GetData("Database"));
        Assert.Throws<IncompatibleProfileException>(() => store.SetData("Database", new Dictionary<string, object>()));
        Assert.Equal(content, File.ReadAllText(main));
        Assert.Equal("[]", File.ReadAllText(temporary));
        Assert.Equal(2, Directory.GetFiles(root).Length);
    }

    [Fact]
    public void DepthOfAnUnrelatedFieldCannotHideTheRootIdentity()
    {
        var main = CurrentPath();
        var contents = "{\"other\":" + new string('[', 80) + "0" + new string(']', 80) + ",\"identity\":\"irony-v2\"}";
        File.WriteAllText(main, contents);
        Assert.Throws<IncompatibleProfileException>(() => OpenStore().GetData("Database"));
        Assert.Equal(contents, File.ReadAllText(main));
    }

    [Fact]
    public void OlderFallbackCannotHideCurrentWriteTemporary()
    {
        var old = Path.Combine(root, "Database_1.0.json");
        var main = CurrentPath();
        var temporary = main + ".tmp";
        const string incompatible = "{\"identity\":\"irony-v2\",\"schema\":3}";
        File.WriteAllText(old, "[]");
        File.WriteAllText(temporary, incompatible);
        var store = OpenStore();

        Assert.Throws<IncompatibleProfileException>(() => store.GetData("Database"));
        Assert.Throws<IncompatibleProfileException>(() => store.SetData("Database", new Dictionary<string, object>()));
        Assert.Equal("[]", File.ReadAllText(old));
        Assert.Equal(incompatible, File.ReadAllText(temporary));
        Assert.False(File.Exists(main));
    }

    [Fact]
    public void ATemporaryProfileThatAppearsAfterStartupIsNotOverwritten()
    {
        var main = CurrentPath();
        File.WriteAllText(main, "[]");
        var store = OpenStore();
        Assert.Empty(store.GetData("Database"));
        const string incompatible = "{\"identity\":\"irony-v2\"}";
        File.WriteAllText(main + ".tmp", incompatible);
        Assert.Throws<IncompatibleProfileException>(() => store.SetData("Database", new Dictionary<string, object>()));
        Assert.Equal("[]", File.ReadAllText(main));
        Assert.Equal(incompatible, File.ReadAllText(main + ".tmp"));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[{\"identity\":\"irony-v2\"}]")]
    [InlineData("{\"inner\":{\"identity\":\"irony-v2\"}}")]
    [InlineData("{\"Identity\":\"irony-v2\"}")]
    [InlineData("{\"identity\":\"IRONY-V2\"}")]
    [InlineData("{\"legacy\":")]
    public void OrdinaryLegacyReadAndUnselectedFilesKeepExistingBehavior(string content)
    {
        var main = CurrentPath();
        File.WriteAllText(main, content);
        var unrelated = Path.Combine(root, "unrelated.json");
        File.WriteAllText(unrelated, "{\"identity\":\"irony-v2\"}");
        Assert.Empty(OpenStore().GetData("Database"));
        Assert.Equal(content, File.ReadAllText(main));
        Assert.Equal("{\"identity\":\"irony-v2\"}", File.ReadAllText(unrelated));
    }

    private string CurrentPath()
    {
        var version = FileVersionInfo.GetVersionInfo(typeof(Storage).Assembly.Location);
        return Path.Combine(root, $"Database_{version.FileMajorPart}.{version.FileMinorPart}.json");
    }

    private IStore OpenStore() => (IStore)Activator.CreateInstance(
        typeof(Storage).Assembly.GetType("IronyModManager.Storage.JsonStore", throwOnError: true)!,
        BindingFlags.NonPublic | BindingFlags.Instance, null, [root], null)!;

    public void Dispose() => Directory.Delete(root, true);
}
