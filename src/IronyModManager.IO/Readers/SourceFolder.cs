using System.IO;
using IronyModManager.IO.Common;

namespace IronyModManager.IO.Readers;

// One folder of a mod while its files are read. Links are followed as v1 does. A folder that contains itself has no finite content.
internal sealed record SourceFolder(string Path, string Id, SourceFolder Parent)
{
    public SourceFolder(string path) : this(path, PatchCompatibility.RootId(path), null) { }

    public SourceFolder Enter(string path)
    {
        var id = PatchCompatibility.RootId(path);
        for (var folder = this; folder != null; folder = folder.Parent)
            if (folder.Id == id) throw new InvalidDataException("A linked folder contains itself.");
        return new(path, id, this);
    }

    public void Verify()
    {
        if (PatchCompatibility.RootId(Path) != Id) throw new IOException("Source folder replaced.");
    }
}
