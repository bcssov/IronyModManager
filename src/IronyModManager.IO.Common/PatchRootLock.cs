using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace IronyModManager.IO.Common;

internal sealed class PatchRootLock : IDisposable
{
    internal readonly record struct Identity(ulong Device, ulong Node);
    private readonly SafeFileHandle handle;

    public PatchRootLock(string controlDirectory) : this(controlDirectory, null) { }

    internal PatchRootLock(string controlDirectory, bool? migrationExclusive)
    {
        if (OperatingSystem.IsWindows())
        {
            handle = OpenWindows(Path.Combine(controlDirectory, PatchCompatibility.LockFile), false, migrationExclusive.HasValue);
            if (migrationExclusive is { } exclusive)
            {
                var offset = new System.Threading.NativeOverlapped();
                if (!LockFileEx(handle, exclusive ? 3u : 1u, 0, 1, 0, ref offset))
                {
                    var failure = NativeFailure();
                    handle.Dispose();
                    throw failure;
                }
            }
            return;
        }

        using var parent = OpenUnixDirectory(controlDirectory);
        var flags = 2 | UnixCreate | UnixCloseOnExec | UnixNoFollow;
        const uint ownerReadWrite = 0x180;
        handle = OwnUnix(OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64
            ? OpenAtDarwinArm64(parent, PatchCompatibility.LockFile, flags, 0, 0, 0, 0, 0, ownerReadWrite)
            : OpenAt(parent, PatchCompatibility.LockFile, flags, ownerReadWrite));
        try
        {
            var identity = ReadUnixIdentity(handle, false, requirePrivateOwner: migrationExclusive.HasValue);
            if (Flock(handle, (migrationExclusive == false ? 1 : 2) | 4) != 0) // LOCK_SH or LOCK_EX, plus LOCK_NB
            {
                throw NativeFailure();
            }
            using var currentEntry = OwnUnix(OpenAt(parent, PatchCompatibility.LockFile, UnixCloseOnExec | UnixNoFollow, 0));
            if (ReadUnixIdentity(currentEntry, false) != identity)
            {
                throw new IOException("The ownership lock was replaced during acquisition.");
            }
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    internal static Identity DescriptorIdentity(SafeFileHandle file) =>
        OperatingSystem.IsWindows() ? ReadWindowsIdentity(file, false) : ReadUnixIdentity(file, false);

    internal static SafeFileHandle OpenDescriptor(string path, bool delete = false, bool write = false, bool readOnly = false)
    {
        if (OperatingSystem.IsWindows())
        {
            // GENERIC_READ | FILE_WRITE_ATTRIBUTES, share read only. Never follow the final link.
            var handle = CreateFile(path, (readOnly ? 0x80000000u : 0x80000100u) | (delete ? 0x10000u : 0u) | (write ? 0x40000000u : 0u), 1, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
            if (!handle.IsInvalid) return handle;
            handle.Dispose();
            throw NativeFailure();
        }
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        return OwnUnix(Open(path, (write ? 2 : 0) | UnixCloseOnExec | UnixNoFollow | (OperatingSystem.IsMacOS() ? 4 : 0x800)));
    }

    internal static Identity IdentifyFile(string path)
    {
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return OperatingSystem.IsWindows() ? ReadWindowsIdentity(file, false) : ReadUnixIdentity(file, false);
    }

    public static Identity IdentifyDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            using var directory = OpenWindows(path, true);
            return ReadWindowsIdentity(directory, true);
        }

        using var unixDirectory = OpenUnixDirectory(path);
        return ReadUnixIdentity(unixDirectory, true);
    }

    public void Dispose()
    {
        // Closing the descriptor releases the native lock on both OS families.
        handle.Dispose();
    }

    private static SafeFileHandle OpenWindows(string path, bool directory, bool byteRangeLock = false)
    {
        const uint noFollow = 0x00200000, backupSemantics = 0x02000000;
        const uint readAttributes = 0x80, readWrite = 0xC0000000;
        const uint openExisting = 3, openAlways = 4;
        var file = CreateFile(path, directory ? readAttributes : readWrite, directory ? 7u : byteRangeLock ? 3u : 0u, IntPtr.Zero,
            directory ? openExisting : openAlways, noFollow | (directory ? backupSemantics : 0u), IntPtr.Zero);
        try
        {
            if (file.IsInvalid)
            {
                throw NativeFailure();
            }
            ReadWindowsIdentity(file, directory);
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private static Identity ReadWindowsIdentity(SafeFileHandle file, bool directory)
    {
        if (!GetFileInformationByHandle(file, out var info))
        {
            throw NativeFailure();
        }
        var attributes = (FileAttributes)info.Attributes;
        if (attributes.HasFlag(FileAttributes.ReparsePoint) &&
            (!GetFileInformationByHandleEx(file, 9, out var tag, 8) || PatchCompatibility.IsLinkTag(tag.Tag)) ||
            attributes.HasFlag(FileAttributes.Directory) != directory || !directory && info.Links != 1)
        {
            throw new IOException("Unexpected ownership lock object.");
        }
        return new Identity(info.Volume, ((ulong)info.IndexHigh << 32) | info.IndexLow);
    }

    private static SafeFileHandle OpenUnixDirectory(string path)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            throw new IOException("The patch ownership lock is unavailable on this platform.");
        }
        var handle = OwnUnix(Open(path, UnixCloseOnExec | UnixNoFollow | (OperatingSystem.IsMacOS() ? 0x100000 : 0x10000)));
        try
        {
            ReadUnixIdentity(handle, true);
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    internal static void VerifyPrivateUnixDirectory(string path)
    {
        using var handle = OpenUnixDirectory(path);
        ReadUnixIdentity(handle, true, requirePrivateOwner: true);
    }

    private static Identity ReadUnixIdentity(SafeFileHandle handle, bool directory, bool requirePrivateOwner = false)
    {
        const int fileType = 0xF000, regular = 0x8000, folder = 0x4000;
        int mode, links;
        uint owner;
        Identity identity;
        if (OperatingSystem.IsLinux())
        {
            var identityFields = requirePrivateOwner ? 0x10fu : 0x105u; // Also request mode and UID for the user gate.
            if (StatX(handle, "", 0x1000, identityFields, out var stat) != 0 || (stat.Mask & identityFields) != identityFields)
            {
                throw NativeFailure();
            }
            identity = new Identity(((ulong)stat.DeviceMajor << 32) | stat.DeviceMinor, stat.Node);
            mode = stat.Mode;
            links = (int)stat.Links;
            owner = stat.Owner;
        }
        else
        {
            DarwinStat stat;
            var result = RuntimeInformation.ProcessArchitecture == Architecture.X64
                ? FStatDarwinX64(handle, out stat) : FStatDarwin(handle, out stat);
            if (result != 0)
            {
                throw NativeFailure();
            }
            identity = new Identity(stat.Device, stat.Node);
            mode = stat.Mode;
            links = stat.Links;
            owner = stat.Owner;
        }
        if ((mode & fileType) != (directory ? folder : regular) || !directory && links != 1 ||
            requirePrivateOwner && (owner != GetEffectiveUserId() || (mode & 0x3f) != 0))
        {
            throw new IOException("Unexpected ownership lock object.");
        }
        return identity;
    }

    private static int UnixCreate => OperatingSystem.IsMacOS() ? 0x200 : 0x40;
    private static int UnixCloseOnExec => OperatingSystem.IsMacOS() ? 0x1000000 : 0x80000;
    private static int UnixNoFollow => OperatingSystem.IsMacOS() ? 0x100 : 0x20000;

    private static SafeFileHandle OwnUnix(int fd) =>
        fd >= 0 ? new SafeFileHandle((IntPtr)fd, true) : throw NativeFailure();

    private static IOException NativeFailure() =>
        new("The shared patch ownership lock could not be verified.", new Win32Exception(Marshal.GetLastPInvokeError()));

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsFileInfo
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsTagInfo
    {
        public uint Attributes, Tag;
    }

    // Prefix fields of Linux struct statx and Darwin's 64-bit struct stat.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxStat
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(20)] public uint Owner;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Node;
        [FieldOffset(136)] public uint DeviceMajor;
        [FieldOffset(140)] public uint DeviceMinor;
    }

    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct DarwinStat
    {
        [FieldOffset(0)] public uint Device;
        [FieldOffset(4)] public ushort Mode;
        [FieldOffset(6)] public ushort Links;
        [FieldOffset(8)] public ulong Node;
        [FieldOffset(16)] public uint Owner;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out WindowsFileInfo info);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out WindowsTagInfo info, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockFileEx(SafeFileHandle file, uint flags, uint reserved, uint lengthLow, uint lengthHigh,
        ref System.Threading.NativeOverlapped offset);

    [DllImport("libc", EntryPoint = "geteuid")]
    internal static extern uint GetEffectiveUserId();

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "openat", SetLastError = true)]
    private static extern int OpenAt(SafeFileHandle directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mode);

    // Darwin arm64 passes openat's variadic mode on the stack, after its eight argument registers.
    [DllImport("libc", EntryPoint = "openat", SetLastError = true)]
    private static extern int OpenAtDarwinArm64(SafeFileHandle directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        int flags, nint unused3, nint unused4, nint unused5, nint unused6, nint unused7, uint mode);

    [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static extern int Flock(SafeFileHandle file, int operation);

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int StatX(SafeFileHandle file, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, out LinuxStat stat);

    [DllImport("libc", EntryPoint = "fstat$INODE64", SetLastError = true)]
    private static extern int FStatDarwinX64(SafeFileHandle file, out DarwinStat stat);

    [DllImport("libc", EntryPoint = "fstat", SetLastError = true)]
    private static extern int FStatDarwin(SafeFileHandle file, out DarwinStat stat);
}
