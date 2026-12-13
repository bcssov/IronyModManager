using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace IronyModManager.IO.Common;

/// <summary>Excludes physical migration while a guarded desktop process may still write.</summary>
public sealed class MigrationUserGate : IDisposable
{
    internal const string DirectoryName = ".irony-v1-m";
    private readonly PatchRootLock lease;

    private MigrationUserGate(string directory, PatchRootLock lease)
    {
        DirectoryPath = directory;
        this.lease = lease;
    }

    public string DirectoryPath { get; }

    public static MigrationUserGate AcquireExclusive() => Acquire(CoordinationPath(), exclusive: true);

    public static string CoordinationPath()
    {
        var parent = OperatingSystem.IsWindows()
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : GetUnixAccountHome();
        if (!Path.IsPathFullyQualified(parent) || !Directory.Exists(parent))
        {
            throw new IOException("The migration coordination parent is unavailable.");
        }

        return Path.Combine(parent, DirectoryName);
    }

    internal static MigrationUserGate Acquire(string directory, bool exclusive)
    {
        VerifyDirectory(directory);
        var identity = PatchRootLock.IdentifyDirectory(directory);
        return AcquireVerified(directory, exclusive, identity);
    }

    public static void VerifyDirectory(string directory)
    {
        for (var parent = Directory.GetParent(directory); parent != null; parent = parent.Parent)
        {
            PatchRootLock.IdentifyDirectory(parent.FullName);
        }

        if (OperatingSystem.IsWindows())
        {
            EnsurePrivateWindowsDirectory(directory);
        }
        else
        {
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            PatchRootLock.VerifyPrivateUnixDirectory(directory);
        }

    }

    private static MigrationUserGate AcquireVerified(string directory, bool exclusive, PatchRootLock.Identity identity)
    {
        var lease = new PatchRootLock(directory, exclusive);
        try
        {
            if (PatchRootLock.IdentifyDirectory(directory) != identity)
            {
                throw new IOException("The migration coordination directory changed during acquisition.");
            }
            return new MigrationUserGate(directory, lease);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    public static bool IsContended(IOException exception)
    {
        return exception.InnerException is Win32Exception native
            && native.NativeErrorCode == (OperatingSystem.IsWindows() ? 33 : OperatingSystem.IsMacOS() ? 35 : 11);
    }

    public string DescribeProfile(string path)
    {
        if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
        {
            return null;
        }
        try
        {
            var identity = PatchRootLock.IdentifyDirectory(Path.TrimEndingDirectorySeparator(path));
            return $"{identity.Device:x16}:{identity.Node:x16}";
        }
        catch (IOException)
        {
            // Profile identity is advisory. The per-user lease still applies.
            return null;
        }
    }

    public void Dispose() => lease.Dispose();

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void EnsurePrivateWindowsDirectory(string directory)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new IOException("The migration coordination user is unavailable.");
        var security = new DirectorySecurity();
        security.SetOwner(user);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        var info = new DirectoryInfo(directory);
        if (!info.Exists)
        {
            info.Create(security);
        }
        PatchRootLock.IdentifyDirectory(directory);
        var actual = info.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
        if (!user.Equals(actual.GetOwner(typeof(SecurityIdentifier))))
        {
            throw new IOException("The migration coordination directory has an unexpected owner.");
        }
        foreach (FileSystemAccessRule rule in actual.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType == AccessControlType.Allow && !user.Equals(rule.IdentityReference))
            {
                throw new IOException("The migration coordination directory is shared with another account.");
            }
        }
    }

    private static string GetUnixAccountHome()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            throw new PlatformNotSupportedException("Migration coordination is unavailable on this platform.");
        }

        var user = PatchRootLock.GetEffectiveUserId();
        var entry = Marshal.AllocHGlobal(128);
        try
        {
            for (var size = 1024; size <= 1024 * 1024; size *= 2)
            {
                var buffer = Marshal.AllocHGlobal(size);
                try
                {
                    var error = GetAccount(user, entry, buffer, (nuint)size, out var result);
                    if (error == 34) // ERANGE
                    {
                        continue;
                    }
                    if (error != 0 || result == IntPtr.Zero)
                    {
                        break;
                    }

                    // passwd has extra change/class fields on Darwin before pw_dir.
                    var homeOffset = OperatingSystem.IsMacOS()
                        ? Marshal.OffsetOf<DarwinAccount>(nameof(DarwinAccount.Home))
                        : Marshal.OffsetOf<LinuxAccount>(nameof(LinuxAccount.Home));
                    var home = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(result, homeOffset.ToInt32()));
                    if (!string.IsNullOrEmpty(home))
                    {
                        return home;
                    }
                    break;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(entry);
        }

        throw new IOException("The home directory of the migration coordination user is unavailable.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LinuxAccount
    {
        public IntPtr Name, Password;
        public uint Uid, Gid;
        public IntPtr Gecos, Home;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DarwinAccount
    {
        public IntPtr Name, Password;
        public uint Uid, Gid;
        public long Change;
        public IntPtr Class, Gecos, Home;
    }

    [DllImport("libc", EntryPoint = "getpwuid_r")]
    private static extern int GetAccount(uint user, IntPtr entry, IntPtr buffer, nuint size, out IntPtr result);
}
