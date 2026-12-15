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

    internal DescriptorPin(string path, DescriptorProof proof, bool delete = false, bool write = false)
    {
        this.path = path;
        this.proof = proof;
        var handle = PatchRootLock.OpenDescriptor(path, delete, write);
        try
        {
            PatchRootLock.DescriptorIdentity(handle);
            stream = new FileStream(handle, write ? FileAccess.ReadWrite : FileAccess.Read, 1);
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
        using var observed = entry == null && stream.CanWrite
            ? File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete) : null;
        var identity = (entry ?? observed) is { } handle ? PatchRootLock.DescriptorIdentity(handle) : PatchRootLock.IdentifyFile(path);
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

    public FileAttributes Attributes => Read();

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle,
        int kind, ref int disposition, int size);

    public static void Remove(string path, DescriptorProof proof, FileAttributes expected)
    {
        using (var pin = new DescriptorPin(path, proof, delete: true))
        {
            if (pin.Read() != expected) throw new IOException();
            try
            {
                if (pin.Apply(false).Locked != false) throw new IOException();
                if (OperatingSystem.IsWindows())
                {
                    var delete = 1;
                    if (!SetFileInformationByHandle(pin.stream.SafeFileHandle, 4, ref delete, sizeof(int)))
                        throw new IOException("Descriptor deletion refused.");
                }
                else
                {
                    pin.Read();
                    File.Delete(path);
                }
            }
            catch
            {
                if (expected.HasFlag(FileAttributes.ReadOnly)) pin.Apply(true);
                throw;
            }
        }
        RequireAbsent(path);
    }

    public static void RequireAbsent(string path)
    {
        try { File.GetAttributes(path); }
        catch (FileNotFoundException) { return; }
        throw new IOException("Descriptor destination occupied.");
    }

    // Existing descriptors are rewritten only through the verified object. Never
    // truncate by name or fall back from create-new to overwrite.
    public static void Publish(string path, DescriptorProof prior, FileAttributes expected, byte[] bytes, bool locked)
    {
        if (prior == null)
        {
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
            Write(file);
        }
        else
        {
            using (var pin = prior.Pin(path))
            {
                if (pin.Read() != expected || pin.Apply(false).Locked != false) throw new IOException();
            }
            try
            {
                using var writer = new DescriptorPin(path, prior, write: true);
                Write(writer.stream);
            }
            catch
            {
                // A competing reader can deny write access after the read-only
                // transition. Restore only on the original, still unmodified file.
                if (expected.HasFlag(FileAttributes.ReadOnly))
                {
                    using var original = prior.Pin(path);
                    original.Apply(true);
                }
                throw;
            }
        }

        void Write(FileStream file)
        {
            var id = PatchRootLock.DescriptorIdentity(file.SafeFileHandle);
            file.Position = 0;
            file.Write(bytes);
            file.SetLength(bytes.Length);
            file.Flush(true);
            var flags = File.GetAttributes(file.SafeFileHandle) | (expected & (FileAttributes.Hidden |
                FileAttributes.System | FileAttributes.Archive | FileAttributes.NotContentIndexed));
            if (locked) flags |= FileAttributes.ReadOnly;
            if (flags != File.GetAttributes(file.SafeFileHandle)) File.SetAttributes(file.SafeFileHandle, flags);
            bool SameEntry()
            {
                using var handle = OperatingSystem.IsWindows()
                    ? File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)
                    : PatchRootLock.OpenDescriptor(path);
                return PatchRootLock.DescriptorIdentity(handle) == id;
            }
            var actual = DescriptorProof.Observe(file);
            if (actual != new DescriptorProof(id.Device, id.Node, Convert.ToHexString(SHA256.HashData(bytes))) ||
                !SameEntry() || File.GetAttributes(file.SafeFileHandle).HasFlag(FileAttributes.ReadOnly) != locked)
                throw new IOException("Unverified descriptor.");
        }
    }

    public void Dispose() => stream.Dispose();
}
