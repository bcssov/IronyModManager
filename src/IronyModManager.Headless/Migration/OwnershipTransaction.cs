using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using IronyModManager.IO.Common;
using IronyModManager.Shared.Configuration;

namespace IronyModManager.Headless.Migration;

// The source and destination store bytes adjudicate publication. A barrier alone
// never authorizes deleting a patch or claiming an existing ownership slot.
internal sealed class OwnershipTransaction(string destination)
{
    private sealed record Journal(int Version, OwnershipPlan Plan, string Digest, string Store, string PublishedHash,
        string Staging, string ProfileDirectory);
    private readonly string parent = Path.GetDirectoryName(destination)!;
    private readonly PatchOwnership ownership = new();
    private string JournalPath => Path.Combine(parent, ".irony-v2-migration.pending.json");
    internal bool Pending => PatchOwnership.Exists(JournalPath, false);
    private static string Barrier(PhysicalRoot root) =>
        Path.Combine(root.Path, PatchCompatibility.OwnershipDirectory, PatchCompatibility.PendingFile);

    internal void Execute(OwnershipPlan plan, string store, string hash, string staging, Action validate, Action publish)
    {
        using var held = ownership.Acquire(plan.Roots);
        validate();
        var journal = new Journal(1, plan, plan.Digest, Path.GetFileName(store), hash, staging,
            PatchCompatibility.DirectoryId(staging ?? destination));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(journal);
        PatchOwnership.Create(JournalPath, bytes);
        try
        {
            var barrier = ownership.Barrier(plan.Transaction, plan.Digest);
            foreach (var root in Targets(plan)) PatchOwnership.Create(Barrier(root), barrier);
            foreach (var root in Targets(plan))
                if (!PatchOwnership.Matches(Barrier(root), barrier)) throw new InvalidDataException("Missing root barrier.");
            foreach (var slot in plan.Slots) ownership.Reserve(slot, plan.Transaction);
            foreach (var slot in plan.Slots)
            {
                if (PatchCompatibility.DirectoryId(slot.Patch) != slot.DirectoryId) throw new InvalidDataException();
                PatchOwnership.Create(slot.Marker, ownership.Marker);
            }
            ValidateEvidence(journal, true);
            publish();
        }
        catch
        {
            Finish(journal, bytes);
            throw;
        }
        Finish(journal, bytes);
    }

    private static PhysicalRoot[] Targets(OwnershipPlan plan) => plan.Roots.DistinctBy(r => r.Id).ToArray();

    internal void Recover()
    {
        if (!Pending) return;
        var bytes = File.ReadAllBytes(JournalPath);
        var journal = JsonSerializer.Deserialize<Journal>(bytes, new JsonSerializerOptions { AllowDuplicateProperties = false })
            ?? throw new InvalidDataException();
        var plan = journal.Plan;
        if (journal.Version != 1 || plan == null || plan.Roots == null || plan.Slots == null || plan.Rows == null ||
            plan.Roots.Any(r => r == null || string.IsNullOrEmpty(r.Data) || string.IsNullOrEmpty(r.Path)) ||
            plan.Rows.Any(r => r == null) || plan.Slots.Any(s => s == null) ||
            string.IsNullOrEmpty(journal.Store) || journal.PublishedHash is not { Length: 64 } ||
            !journal.PublishedHash.All(char.IsAsciiHexDigitUpper) || plan.SourceDigest is not { Length: 64 } ||
            !plan.SourceDigest.All(char.IsAsciiHexDigitUpper) || (journal.Staging == null ?
                plan.SourceKind is not ("schema2" or "schema3") : plan.SourceKind != "v1") ||
            plan.Transaction == Guid.Empty || plan.ParentId != PatchCompatibility.DirectoryId(parent) ||
            journal.Digest != plan.Digest || Path.GetFileName(journal.Store) != journal.Store ||
            !journal.Store.StartsWith("irony-v2-", StringComparison.Ordinal) || !journal.Store.EndsWith(".json", StringComparison.Ordinal) ||
            journal.Staging != null && journal.Staging != Path.Combine(parent, ".irony-v2-migration-" + plan.Transaction.ToString("N")) ||
            plan.Slots.Any(s => !plan.Roots.Contains(s.Root) || !plan.Rows.Any(r => r.Owner == s.Owner && r.Leaf == s.Leaf)))
            throw new InvalidDataException("Invalid migration journal.");
        using var held = ownership.Acquire(plan.Roots, recovery: true);
        Finish(journal, bytes);
    }

    private void ValidateEvidence(Journal journal, bool published)
    {
        var plan = journal.Plan;
        var barrier = ownership.Barrier(plan.Transaction, plan.Digest);
        foreach (var root in Targets(plan))
        {
            root.Verify();
            var path = Barrier(root);
            if (PatchOwnership.Exists(path, false) && !PatchOwnership.Matches(path, barrier)) throw new InvalidDataException();
        }
        foreach (var slot in plan.Slots)
        {
            ownership.CheckSlot(slot, false);
            if (PatchCompatibility.DirectoryId(slot.Patch) != slot.DirectoryId) throw new InvalidDataException();
            var pending = PatchOwnership.Matches(slot.OwnerPath, ownership.Record(slot, plan.Transaction, true));
            var committed = PatchOwnership.Matches(slot.OwnerPath, ownership.Record(slot, plan.Transaction, false));
            var marked = PatchOwnership.Matches(slot.Marker, ownership.Marker);
            if (PatchOwnership.Exists(slot.Marker, false) && !marked ||
                PatchOwnership.Exists(slot.Slot, true) && !pending && !committed ||
                pending && !PatchOwnership.Matches(Barrier(slot.Root), barrier) ||
                (published ? !marked || !pending && !committed : committed || marked && !pending))
                throw new InvalidDataException("Uncertain migration evidence.");
        }
    }

    private void Finish(Journal journal, byte[] bytes)
    {
        if (!PatchOwnership.Matches(JournalPath, bytes)) throw new InvalidDataException();
        var plan = journal.Plan;
        var store = Path.Combine(destination, journal.Store);
        var present = PatchOwnership.Exists(destination, true);
        if (present && PatchOwnership.Exists(Path.Combine(destination, "collection-work.json"), false))
            throw new InvalidDataException("Conflicting collection recovery.");
        if (string.IsNullOrEmpty(journal.ProfileDirectory) ||
            (journal.Staging == null ? !present : PatchOwnership.Exists(journal.Staging, true) == present) ||
            PatchCompatibility.DirectoryId(present ? destination : journal.Staging) != journal.ProfileDirectory)
            throw new InvalidDataException();
        var digest = present && PatchOwnership.Exists(store, false) ? OwnershipPlan.Hash(File.ReadAllBytes(store)) : null;
        var published = digest == journal.PublishedHash;
        if (published)
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(store));
            if (json.RootElement.GetProperty("migrationReceipt").Deserialize<MigrationReceipt>(new JsonSerializerOptions(JsonSerializerDefaults.Web)) != plan.Receipt)
                throw new InvalidDataException();
        }
        else if (journal.Staging == null ? digest != plan.SourceDigest :
                 present || !PatchOwnership.Exists(journal.Staging, true) ||
                 !PatchOwnership.Exists(Path.Combine(journal.Staging, journal.Store), false) ||
                 OwnershipPlan.Hash(File.ReadAllBytes(Path.Combine(journal.Staging, journal.Store))) != journal.PublishedHash)
            throw new InvalidDataException("Cannot prove migration outcome.");

        ValidateEvidence(journal, published);
        foreach (var slot in plan.Slots)
        {
            if (published) ownership.Commit(slot, plan.Transaction);
            else
            {
                if (PatchOwnership.Matches(slot.Marker, ownership.Marker)) File.Delete(slot.Marker);
                ownership.Release(slot, plan.Transaction, true);
            }
        }
        foreach (var slot in plan.Slots)
        {
            if (published)
            {
                if (ownership.VerifyCommitted(slot) != plan.Transaction) throw new InvalidDataException();
            }
            else if (PatchOwnership.Exists(slot.Marker, false) || PatchOwnership.Exists(slot.Slot, true)) throw new InvalidDataException();
        }
        foreach (var root in Targets(plan))
        {
            var path = Barrier(root);
            if (!PatchOwnership.Exists(path, false)) continue;
            if (!PatchOwnership.Matches(path, ownership.Barrier(plan.Transaction, plan.Digest))) throw new InvalidDataException();
            File.Delete(path);
        }
        if (!PatchOwnership.Matches(JournalPath, bytes)) throw new InvalidDataException();
        File.Delete(JournalPath);
    }
}
