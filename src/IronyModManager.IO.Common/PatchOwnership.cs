using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using IronyModManager.Shared;

namespace IronyModManager.IO.Common;

public sealed record PhysicalRoot(string Data, string DataId, string Path, string Id)
{
    public PatchTarget Target => new(Path, null, GameData: Data);

    public void Verify()
    {
        if (PatchCompatibility.RootId(Data) != DataId || PatchCompatibility.RootId(Path) != Id)
            throw new PatchCompatibilityException();
    }
}

public sealed record OwnershipSlot(PhysicalRoot Root, string Leaf, Guid Owner, string DirectoryId)
{
    public string Control => Path.Combine(Root.Path, PatchCompatibility.OwnershipDirectory);
    public string Slot => Path.Combine(Control, Leaf);
    public string OwnerPath => Path.Combine(Slot, PatchCompatibility.OwnerFile);
    public string Patch => Path.Combine(Root.Path, Leaf);
    public string Marker => Path.Combine(Patch, PatchCompatibility.EmbeddedFile);
}

// All writers must hold the full ordered physical lease. Compare the exact bytes
// produced by this writer before undoing any reservation or control file.
public sealed class PatchOwnership
{
    private readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web) { AllowDuplicateProperties = false };
    private sealed record OwnerRecord(string IronyFormat, int IronyFormatVersion, string State, Guid OwnershipId,
        Guid TransactionId, string PatchDirectoryName);

    // A root named here is only read, so the lease does not need permission to write into it.
    public IDisposable Acquire(PhysicalRoot[] roots, bool recovery = false, string reading = null)
    {
        var targets = roots.Select(r => r.Target with { ReadOnly = reading != null && r.Path == reading }).ToArray();
        var locks = new PatchCompatibility();
        var held = recovery ? locks.Coordinate(targets) : locks.Acquire(targets);
        try
        {
            foreach (var root in roots) root.Verify();
            return held;
        }
        catch
        {
            held.Dispose();
            throw;
        }
    }

    public static bool Exists(string path, bool directory)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.ReparsePoint) &&
                    PatchCompatibility.IsLink(directory ? new DirectoryInfo(path) : new FileInfo(path)) || attributes.HasFlag(FileAttributes.Directory) != directory)
                throw new PatchCompatibilityException();
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    public static void CheckName(string directory, string name, bool absent)
    {
        if (!Exists(directory, true)) return;
        foreach (var path in Directory.EnumerateFileSystemEntries(directory))
        {
            var actual = Path.GetFileName(path);
            if (actual.Equals(name, StringComparison.OrdinalIgnoreCase) && (absent || actual != name))
                throw new PatchCompatibilityException();
        }
    }

    // The configured folder itself may be a link. Everything below it is still checked strictly.
    public static void CheckRootName(string root, string name, bool absent) => CheckName(PatchCompatibility.Physical(root), name, absent);

    public void CheckSlot(OwnershipSlot slot, bool absent)
    {
        slot.Root.Verify();
        if (slot.Owner == Guid.Empty || slot.Leaf is null or "" or "." or ".." || slot.Leaf.EndsWith('.') ||
            slot.Leaf.EndsWith(' ') || slot.Leaf.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            slot.Leaf.Contains('\\') || PatchCompatibility.IsReserved(slot.Leaf)) throw new PatchCompatibilityException();
        CheckRootName(slot.Root.Path, slot.Leaf, false);
        CheckName(slot.Control, slot.Leaf, absent);
        if (Exists(slot.Slot, true) && (absent || Directory.EnumerateFileSystemEntries(slot.Slot).Any(p => p != slot.OwnerPath)))
            throw new PatchCompatibilityException();
    }

    public byte[] Barrier(Guid transactionId, string planDigest) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        ironyFormat = PatchCompatibility.PatchIdentity, ironyFormatVersion = 1, state = "pending", transactionId, planDigest
    });

    public byte[] Marker => JsonSerializer.SerializeToUtf8Bytes(new { ironyFormat = PatchCompatibility.PatchIdentity, ironyFormatVersion = 1 });

    public byte[] Record(OwnershipSlot slot, Guid transactionId, bool pending) => JsonSerializer.SerializeToUtf8Bytes(
        new OwnerRecord(PatchCompatibility.PatchIdentity, 1, pending ? "pending" : "committed", slot.Owner, transactionId, slot.Leaf), json);

    public static bool Matches(string path, byte[] bytes) => Exists(path, false) && new FileInfo(path).Length == bytes.Length &&
        File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes);

    public static void Create(string path, byte[] bytes)
    {
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            file.Write(bytes);
            file.Flush(true);
        }
        if (!Matches(path, bytes)) throw new IOException("Ownership write mismatch.");
    }

    public void Reserve(OwnershipSlot slot, Guid transaction)
    {
        CheckSlot(slot, true);
        Directory.CreateDirectory(slot.Slot);
        Create(slot.OwnerPath, Record(slot, transaction, true));
    }

    public void Commit(OwnershipSlot slot, Guid transaction)
    {
        CheckSlot(slot, false);
        var final = Record(slot, transaction, false);
        if (Matches(slot.OwnerPath, final)) return;
        if (!Matches(slot.OwnerPath, Record(slot, transaction, true))) throw new PatchCompatibilityException();
        var temporary = Path.Combine(slot.Control, ".commit-" + transaction.ToString("N"));
        if (!Exists(temporary, false)) Create(temporary, final);
        if (!Matches(temporary, final)) throw new PatchCompatibilityException();
        File.Move(temporary, slot.OwnerPath, true);
        if (!Matches(slot.OwnerPath, final)) throw new PatchCompatibilityException();
    }

    // Named by the random owner ID, so only the same collection can continue or remove it.
    private string Unfinished(OwnershipSlot slot) => Path.Combine(slot.Control, ".commit-" + slot.Owner.ToString("N"));

    // Links a folder that has no owner. The record appears whole or not at all. A record of the same owner stays
    // as it is, so a link that stopped halfway can simply be repeated.
    public void Adopt(OwnershipSlot slot, Guid transaction)
    {
        CheckSlot(slot, false);
        if (Exists(slot.Slot, true) && Exists(slot.OwnerPath, false))
        {
            VerifyCommitted(slot);
            return;
        }
        Directory.CreateDirectory(slot.Control);
        var temporary = Unfinished(slot);
        if (Exists(temporary, false)) File.Delete(temporary);
        Create(temporary, Record(slot, transaction, false));
        Directory.CreateDirectory(slot.Slot);
        File.Move(temporary, slot.OwnerPath);
        if (VerifyCommitted(slot) != transaction) throw new PatchCompatibilityException();
    }

    // Gives a folder with a proven owner to another one. The record is replaced as a whole, so one of both is always right.
    public void HandOver(OwnershipSlot slot, Guid owner, Guid transaction)
    {
        var target = slot with { Owner = owner };
        if (slot.Owner == owner)
        {
            VerifyCommitted(slot);
            return;
        }
        var previous = VerifyCommitted(slot);
        ForgetUnfinished(target);
        var temporary = Unfinished(target);
        Create(temporary, Record(target, transaction, false));
        if (VerifyCommitted(slot) != previous) throw new PatchCompatibilityException();
        File.Move(temporary, slot.OwnerPath, true);
        if (VerifyCommitted(target) != transaction) throw new PatchCompatibilityException();
    }

    public void ForgetUnfinished(OwnershipSlot slot)
    {
        if (Exists(Unfinished(slot), false)) File.Delete(Unfinished(slot));
    }

    // Removes only what certainly belongs to this owner and this name.
    public void Forget(OwnershipSlot slot)
    {
        if (Exists(slot.Patch, true)) return;
        CheckSlot(slot, false);
        var temporary = Unfinished(slot);
        if (Exists(temporary, false))
        {
            if (Exists(slot.Slot, true) && !Directory.EnumerateFileSystemEntries(slot.Slot).Any()) Directory.Delete(slot.Slot);
            File.Delete(temporary);
        }
        if (Exists(slot.Slot, true)) Release(slot, VerifyCommitted(slot), false);
    }

    public Guid VerifyCommitted(OwnershipSlot slot)
    {
        CheckSlot(slot, false);
        if (!Exists(slot.Slot, true) || !Exists(slot.OwnerPath, false) || new FileInfo(slot.OwnerPath).Length > 4096)
            throw new PatchMismatchException();
        OwnerRecord record;
        try { record = JsonSerializer.Deserialize<OwnerRecord>(File.ReadAllBytes(slot.OwnerPath), json); }
        catch (JsonException) { throw new PatchMismatchException(); }
        if (record == null || record.TransactionId == Guid.Empty || !Matches(slot.OwnerPath, Record(slot, record.TransactionId, false)))
            throw new PatchMismatchException();
        if (Exists(slot.Patch, true) && !Matches(slot.Marker, Marker)) throw new PatchMismatchException();
        return record.TransactionId;
    }

    public void Release(OwnershipSlot slot, Guid transaction, bool pending)
    {
        CheckSlot(slot, false);
        if (!Exists(slot.Slot, true)) return;
        if (!Matches(slot.OwnerPath, Record(slot, transaction, pending))) throw new PatchCompatibilityException();
        File.Delete(slot.OwnerPath);
        Directory.Delete(slot.Slot);
    }
}
