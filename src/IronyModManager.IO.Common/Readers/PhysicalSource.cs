using System.IO;

namespace IronyModManager.IO.Common.Readers;

public enum SourceKind { Absent, Directory, Archive, Unsupported, Denied, Unavailable, Unsafe, Ambiguous }

public sealed record PhysicalSource(SourceKind Kind, string Identity = null, long Length = 0, long Modified = 0)
{
    public bool Present => Kind is SourceKind.Directory or SourceKind.Archive;
    public void RequireKnown()
    {
        if (!Present && Kind is not (SourceKind.Absent or SourceKind.Unsupported))
            throw new IOException($"Incomplete physical source observation ({Kind}).");
    }
}

public sealed record ContentDigest(string File, string Hash, long Bytes);

public sealed class SourceIdentity
{
    public string Observe(string path, bool directory)
    {
        var id = directory ? PatchRootLock.IdentifyDirectory(path) : PatchRootLock.IdentifyFile(path);
        return $"{id.Device:X16}{id.Node:X16}";
    }
}
