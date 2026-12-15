using System;
using System.IO;
using System.Security.Cryptography;

namespace IronyModManager.IO.Common.Readers;

// Ephemeral scan evidence. Never persist it in the parsed descriptor catalog.
public sealed record DescriptorProof(ulong Device, ulong Node, string Digest)
{
    public static string Read(string path, out DescriptorProof proof)
    {
        using var stream = File.OpenRead(path);
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        proof = Observe(stream, bytes);
        using var reader = new StreamReader(new MemoryStream(bytes));
        return reader.ReadToEnd();
    }

    internal static DescriptorProof Observe(FileStream stream, byte[] bytes = null)
    {
        try
        {
            var id = PatchRootLock.DescriptorIdentity(stream.SafeFileHandle);
            stream.Position = 0;
            return new(id.Device, id.Node, Convert.ToHexString(bytes == null ? SHA256.HashData(stream) : SHA256.HashData(bytes)));
        }
        catch (IOException) { return null; } // A readable alias grants no write authority.
    }

    public DescriptorPin Pin(string path) => new(path, this);
}

public sealed class DescriptorPin : IDisposable
{
    private readonly FileStream stream;
    private readonly string path;
    private readonly DescriptorProof proof;

    internal DescriptorPin(string path, DescriptorProof proof)
    {
        this.path = path;
        this.proof = proof;
        var handle = PatchRootLock.OpenDescriptor(path);
        try
        {
            PatchRootLock.DescriptorIdentity(handle);
            stream = new FileStream(handle, FileAccess.Read, 1);
            Read();
        }
        catch
        {
            stream?.Dispose();
            handle.Dispose();
            throw;
        }
    }

    private FileAttributes Read()
    {
        using var entry = OperatingSystem.IsWindows() ? null : PatchRootLock.OpenDescriptor(path);
        var identity = entry == null ? PatchRootLock.IdentifyFile(path) : PatchRootLock.DescriptorIdentity(entry);
        if (identity.Device != proof.Device || identity.Node != proof.Node || DescriptorProof.Observe(stream) != proof)
            throw new IOException("Descriptor binding changed.");
        return File.GetAttributes(stream.SafeFileHandle);
    }

    public (string Outcome, bool? Locked) Apply(bool locked)
    {
        var before = Read();
        if (before.HasFlag(FileAttributes.ReadOnly) == locked) return ("unchanged", locked);
        var desired = locked ? before | FileAttributes.ReadOnly : before & ~FileAttributes.ReadOnly;
        try
        {
            File.SetAttributes(stream.SafeFileHandle, desired == 0 ? FileAttributes.Normal : desired);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // A failed call does not prove that the filesystem is unchanged.
        }
        try
        {
            var actual = Read();
            return ((actual & ~FileAttributes.Normal) == (desired & ~FileAttributes.Normal) ? "changed" : "failed",
                actual.HasFlag(FileAttributes.ReadOnly));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return ("uncertain", null);
        }
    }

    public void Dispose() => stream.Dispose();
}
