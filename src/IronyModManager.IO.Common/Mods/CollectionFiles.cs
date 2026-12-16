using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace IronyModManager.IO.Common.Mods;

public sealed record PortableMember(string Descriptor, string Name, string Path, long? SteamId, long? ParadoxId, int Fields = 15, bool HasSource = false, string Bundle = null);
public sealed record PortableOrder(string Format, string Name, string Game, PortableMember[] Members, bool Enabled = true,
    bool Patch = false, long PatchBytes = 0, long ModBytes = 0, string[] Bundles = null, string Digest = null, Dictionary<string,string[]> ArchiveDescriptors = null);
public sealed record PortableAsset(string Key, string Path);
public sealed record MergeInput(string Path, bool Patch, string Archive, byte[] Descriptor, string[] Replace);
public sealed record MergeEvidence(string Digest, long Bytes, int Files);
public interface IMergePayload
{
    MergeEvidence Generate(MergeInput[] inputs, string[] prefixes, string destination, CancellationToken token);
}
public interface ICollectionFiles
{
    PortableOrder Inspect(string file, string database, CancellationToken token);
    void Unpack(string file, PortableOrder reviewed, string patch, string mods, CancellationToken token);
    void Write(Stream destination, PortableOrder order, string patch, IEnumerable<PortableAsset> assets, CancellationToken token);
}
