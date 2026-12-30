using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using IronyModManager.IO.Common;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;

namespace IronyModManager.Services;

// The patches of deleted collections that the user kept. They lie in a file of their own beside the profile: the collections
// and the schema stay as they are, and a build that does not know the file leaves it alone.
internal sealed class KeptPatchStore(string profile)
{
    // Root is the identity of the mod folder. It only tells a deleted patch from one in a folder that is not used any more.
    // Place is the full path at that time. It is only shown to the user, never opened.
    // Next is the collection that is about to take the patch over. Until the profile names the folder, either owner is right.
    // Deleting means that the user asked for the permanent deletion and the folder may already be moved aside.
    internal sealed record Entry(string Game, string Name, string Patch, Guid Owner, string Root, string Place, DateTime Deleted,
        Guid? Next = null, bool Deleting = false)
    {
        public string Id => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Game + "\n" + Patch.ToUpperInvariant())));

        public bool Same(Entry other) => Same(other.Game, other.Patch);

        // The collection lives, so the patch is not kept. This also decides after a crash and after a restored profile.
        public bool Used(IEnumerable<IModCollection> rows) => rows.Any(row => Same(row.Game, row.PatchDirectoryName));

        private bool Same(string game, string patch) => Game == game && Patch.Equals(patch, StringComparison.OrdinalIgnoreCase);
    }

    private sealed record Document(string IronyFormat, int IronyFormatVersion, Entry[] Entries);

    private const string Format = "irony-kept-patches";
    private readonly string path = Path.Combine(profile, "kept-patches.json");

    // A file that cannot be understood is never replaced. The folders it names stay on the disk.
    public Entry[] Read()
    {
        try { return Load(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw Unusable(ex); }
    }

    private InvalidDataException Unusable(Exception ex = null) =>
        new InvalidDataException("The list of the kept patches cannot be used.", ex).Because("history", path);

    private Entry[] Load()
    {
        if (!PatchOwnership.Exists(path, false)) return [];
        Document document;
        try
        {
            using var stream = new FileRetry(CancellationToken.None).Run(() => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read));
            if (stream.Length > 16 << 20) throw Unusable();
            document = JsonSerializer.Deserialize<Document>(stream);
        }
        catch (JsonException ex) { throw Unusable(ex); }
        if (document is not { IronyFormat: Format, IronyFormatVersion: 1, Entries: { } entries } ||
            entries.Any(e => e == null || string.IsNullOrEmpty(e.Game) || e.Name == null || e.Owner == Guid.Empty || string.IsNullOrEmpty(e.Root) || string.IsNullOrEmpty(e.Place) || e.Next == Guid.Empty ||
                !CollectionPatch.Valid(e.Patch) || e.Patch.Length == CollectionPatch.Prefix.Length || e.Patch.EndsWith('.') || e.Patch.EndsWith(' ')) ||
            entries.DistinctBy(e => e.Id).Count() != entries.Length) throw Unusable();
        return entries;
    }

    public void Put(Entry entry) => Write([.. Read().Where(e => !e.Same(entry)), entry]);

    public void Remove(Entry entry) => Write([.. Read().Where(e => !e.Same(entry))]);

    private void Write(Entry[] entries)
    {
        try { Save(entries); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw Unusable(ex); }
    }

    private void Save(Entry[] entries)
    {
        var temporary = path + ".tmp";
        if (PatchOwnership.Exists(temporary, false)) File.Delete(temporary);
        if (entries.Length == 0)
        {
            new FileRetry(CancellationToken.None).Run(() => File.Delete(path));
            return;
        }
        PatchOwnership.Create(temporary, JsonSerializer.SerializeToUtf8Bytes(new Document(Format, 1, entries)));
        new FileRetry(CancellationToken.None).Run(() => File.Move(temporary, path, true));
    }
}
