namespace IronyModManager.IO.Common.Readers;

/// <summary>One mod folder and the metadata file observed inside it. File.FileName is the full folder path.</summary>
public sealed record MetadataFolder(string Path, int Depth, IFileInfo File);
