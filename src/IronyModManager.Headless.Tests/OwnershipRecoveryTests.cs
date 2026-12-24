using System;
using System.IO;
using System.Text.Json;
using IronyModManager.Headless.Migration;
using IronyModManager.IO.Common;
using Xunit;

namespace IronyModManager.Headless.Tests;

public sealed class OwnershipRecoveryTests : EngineProcess
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Recovery_requires_original_directory_even_with_identical_store_bytes(bool published)
    {
        var data = NewDirectory("data");
        var mod = Directory.CreateDirectory(Path.Combine(data, "mod")).FullName;
        var physical = new PhysicalRoot(data, PatchCompatibility.DirectoryId(data), mod, PatchCompatibility.DirectoryId(mod));
        var leaf = "IronyModManager_Frontier";
        var patch = Directory.CreateDirectory(Path.Combine(mod, leaf)).FullName;
        var slot = new OwnershipSlot(physical, leaf, Guid.NewGuid(), PatchCompatibility.DirectoryId(patch));
        var row = new EnrollmentRow("Stellaris", leaf, new string('A', 64), slot.Owner, data, null);
        var plan = new OwnershipPlan(Guid.NewGuid(), "v1", new string('B', 64), PatchCompatibility.DirectoryId(root),
            [row], [physical], [slot]);
        var staging = NewDirectory(".irony-v2-migration-" + plan.Transaction.ToString("N"));
        var original = Path.Combine(root, "original");
        var location = published ? Profile : staging;
        var store = "irony-v2-test.json";
        var content = JsonSerializer.SerializeToUtf8Bytes(new { migrationReceipt = plan.Receipt }, JsonSerializerOptions.Web);
        File.WriteAllBytes(Path.Combine(staging, store), content);
        var work = new OwnershipTransaction(Profile);
        var barrier = Path.Combine(slot.Control, PatchCompatibility.PendingFile);

        // Replace the directory on either side of the real publication boundary.
        Assert.Throws<InvalidDataException>(() => work.Execute(plan, store, OwnershipPlan.Hash(content), staging, () => { }, () =>
        {
            if (published) Directory.Move(staging, Profile);
            Directory.Move(location, original);
            Directory.CreateDirectory(location);
            File.WriteAllBytes(Path.Combine(location, store), content);
        }));
        var pending = File.ReadAllBytes(slot.OwnerPath);
        var journal = Path.Combine(root, ".irony-v2-migration.pending.json");
        var evidence = File.ReadAllBytes(journal);
        Assert.Throws<InvalidDataException>(() => new OwnershipTransaction(Profile).Recover());
        Assert.Equal(pending, File.ReadAllBytes(slot.OwnerPath));
        Assert.Equal(evidence, File.ReadAllBytes(journal));
        Assert.True(File.Exists(barrier));
        Assert.True(File.Exists(slot.Marker));

        Directory.Move(location, Path.Combine(root, "clone"));
        Directory.Move(original, location);
        new OwnershipTransaction(Profile).Recover();
        new OwnershipTransaction(Profile).Recover();
        Assert.False(work.Pending);
        Assert.False(File.Exists(barrier));
        Assert.Equal(published, File.Exists(slot.Marker));
        Assert.Equal(published, Directory.Exists(slot.Slot));
        if (published) Assert.Equal(plan.Transaction, new PatchOwnership().VerifyCommitted(slot));
        Assert.Equal(content, File.ReadAllBytes(Path.Combine(location, store)));
    }
}
