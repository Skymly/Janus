using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Janus.Runtime;

// Paths, creation times and even the bytes can all survive an editor's save-as/rename.
// Capture identity from the *same handle* as the snapshot or the guarded write.
internal readonly record struct WorkspaceFileIdentity(long Volume, long File, long High,
    int Links = 1, long Changed = 0, long ChangedNanos = 0)
{
    internal static WorkspaceFileIdentity Read(SafeFileHandle handle)
    {
        if (OperatingSystem.IsWindows())
        {
            const int FileIdInfo = 18, FileStandardInfo = 1;
            if (!GetFileInformationByHandleEx(handle, FileIdInfo, out FileId id, 24) ||
                !GetFileInformationByHandleEx(handle, FileStandardInfo, out StandardInfo info, 24))
                throw IdentityError();
            return new(id.Volume, id.Low, id.High, info.NumberOfLinks);
        }

        if (FStat(handle, out var stat) != 0) throw IdentityError();
        return new(stat.Device, stat.Inode, 0, stat.HardLinkCount, stat.CTime, stat.CTimeNsec);
    }

    // Only passive observation uses this sharing policy. Guarded edits still require
    // their own pin/lock and never use these observations as authority to write.
    private const FileShare ObserveShare = FileShare.ReadWrite | FileShare.Delete;

    internal static FileStream OpenSample(string path, bool asynchronous)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, ObserveShare, 1, asynchronous);
        // Release any advisory shared flock acquired by FileStream on Unix.
        // Consistency is checked by observation, not enforced by a reader lock.
        if (OperatingSystem.IsWindows()) return stream;
        try
        {
            LockUnix(stream.SafeFileHandle, exclusive: false);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    // Change markers are local to one sampling pass. They never enter the content
    // digest: touching a stable file between two passes is not a content change.
    internal readonly record struct Observation(WorkspaceFileIdentity Identity, long Size, long Written, long ChangeMarker)
    {
        internal bool StillOpenVersion(SafeFileHandle handle)
        {
            try { return Observe(handle) == this; }
            catch (IOException) { return false; } // Includes Windows delete-pending handles.
        }

        internal bool StillAtPath(string path, bool directory)
        {
            try { return ObservePath(path, directory) == this; }
            catch (IOException) { return false; }
        }
    }

    private static Observation Observe(SafeFileHandle handle, bool directory = false)
    {
        if (OperatingSystem.IsWindows())
        {
            const int FileBasicInfo = 0, FileStandardInfo = 1, FileIdInfo = 18;
            if (!GetFileInformationByHandleEx(handle, FileBasicInfo, out BasicInfo basic, 40) ||
                !GetFileInformationByHandleEx(handle, FileStandardInfo, out StandardInfo info, 24) ||
                !GetFileInformationByHandleEx(handle, FileIdInfo, out FileId id, 24))
                throw IdentityError();
            if ((basic.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Offline)) != 0 ||
                basic.Attributes.HasFlag(FileAttributes.Directory) != directory || (info.Flags & 0xff) != 0)
                throw new IOException("Workspace entry is no longer accessible.");
            return new(new(id.Volume, id.Low, id.High, info.NumberOfLinks), info.EndOfFile, basic.LastWrite, basic.Change);
        }
        if (FStat(handle, out var stat) != 0) throw IdentityError();
        return ObserveUnix(stat, directory);
    }

    private static Observation ObserveUnix(FileStatus stat, bool directory)
    {
        if ((stat.Mode & 0xF000) != (directory ? 0x4000 : 0x8000))
            throw new IOException("Unexpected workspace entry type.");
        return new(new(stat.Device, stat.Inode, 0, stat.HardLinkCount, stat.CTime, stat.CTimeNsec),
            stat.Size, stat.MTime, stat.MTimeNsec);
    }

    internal static Observation ObservePath(string path, bool directory = false)
    {
        if (OperatingSystem.IsWindows())
        {
            const int OpenReparsePoint = 0x00200000;
            using var handle = OpenAttributes(path, ObserveShare, OpenReparsePoint);
            return Observe(handle, directory);
        }
        if (LStat(path, out var stat) != 0) throw IdentityError();
        return ObserveUnix(stat, directory);
    }

    internal static WorkspaceFileIdentity DirectoryId(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            using var handle = OpenAttributes(path, ObserveShare);
            return Read(handle) with { Links = 1 };
        }
        if (Stat(path, out var stat) != 0) throw IdentityError();
        return new(stat.Device, stat.Inode, 0);
    }

    // Hold the Unix inode through approval even if unlinked, without retaining a
    // shared flock. Require a real exclusive flock during the guarded update:
    // FileShare.None alone can silently ignore an unsupported file system.
    internal static void LockUnix(SafeFileHandle handle, bool exclusive)
    {
        const int Exclusive = 2, NonBlocking = 4, Unlock = 8;
        if (!OperatingSystem.IsWindows() && FLock(handle, exclusive ? Exclusive | NonBlocking : Unlock) != 0)
            throw new IOException("Could not lock the workspace file.", new Win32Exception(Marshal.GetLastPInvokeError()));
    }

    // POSIX permits unlink/rename while a descriptor is locked. Never switch to a
    // replacement inode or publish an Applied event for a detached descriptor.
    internal bool StillNamed(string full) => OperatingSystem.IsWindows() ||
        Stat(full, out var stat) == 0 && stat.Device == Volume && stat.Inode == File && stat.HardLinkCount == 1;

    // Never open a named pipe or device while sampling a dependency tree.
    internal static bool IsRegularFile(string full) => OperatingSystem.IsWindows() ||
        Stat(full, out var stat) == 0 && (stat.Mode & 0xF000) == 0x8000;

    internal static SafeFileHandle? PinDirectory(string path) =>
        OperatingSystem.IsWindows() ? OpenAttributes(path, FileShare.ReadWrite) : null;

    private static SafeFileHandle OpenAttributes(string path, FileShare share, int flags = 0)
    {
        const int ReadAttributes = 0x80, OpenExisting = 3, BackupSemantics = 0x02000000;
        var handle = CreateFileW(path, ReadAttributes, share, IntPtr.Zero, OpenExisting, BackupSemantics | flags, IntPtr.Zero);
        if (handle.IsInvalid) throw IdentityError();
        return handle;
    }

    internal static SafeFileHandle CreateNewWindows(string path)
    {
        // DELETE access allows cleanup by this very handle after an I/O error.
        const int GenericWrite = 0x40000000, Delete = 0x10000, ReadAttributes = 0x80, CreateNew = 1;
        var handle = CreateFileW(path, GenericWrite | Delete | ReadAttributes, FileShare.None,
            IntPtr.Zero, CreateNew, 0, IntPtr.Zero);
        if (handle.IsInvalid) throw new IOException("Cannot create a new workspace file.", new Win32Exception(Marshal.GetLastPInvokeError()));
        return handle;
    }

    internal static void DiscardNewWindows(SafeFileHandle handle)
    {
        const int FileDispositionInfo = 4;
        int delete = 1;
        if (!SetFileInformationByHandle(handle, FileDispositionInfo, ref delete, 4))
            throw new IOException("Cannot remove the incomplete file.", new Win32Exception(Marshal.GetLastPInvokeError()));
    }

    internal static void PublishNewUnix(string staged, string full)
    {
        if (Link(staged, full) != 0)
            throw new IOException("Cannot create a new workspace file.", new Win32Exception(Marshal.GetLastPInvokeError()));
    }

    private static IOException IdentityError() =>
        new("Cannot verify the workspace file identity.", new Win32Exception(Marshal.GetLastPInvokeError()));

    [StructLayout(LayoutKind.Sequential)]
    private struct FileId { internal long Volume, Low, High; }

    [StructLayout(LayoutKind.Sequential)]
    private struct StandardInfo { internal long AllocationSize, EndOfFile; internal int NumberOfLinks, Flags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInfo
    {
        internal long Creation, LastAccess, LastWrite, Change;
        internal FileAttributes Attributes;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out BasicInfo info, int length);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, int access, FileShare share, IntPtr security,
        int creation, int flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, ref int info, int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out StandardInfo info, int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out FileId id, int length);

    // .NET 11's System.Native FileStatus normalizes platform-specific stat layouts.
    [StructLayout(LayoutKind.Sequential)]
    private struct FileStatus
    {
        internal int Flags, Mode, Uid, Gid;
        internal long Size, ATime, ATimeNsec, MTime, MTimeNsec, CTime, CTimeNsec, BirthTime, BirthTimeNsec;
        internal long Device, RDevice, Inode;
        internal int UserFlags, HardLinkCount;
    }

    [DllImport("System.Native", EntryPoint = "SystemNative_FStat", SetLastError = true)]
    private static extern int FStat(SafeFileHandle handle, out FileStatus status);

    [DllImport("System.Native", EntryPoint = "SystemNative_FLock", SetLastError = true)]
    private static extern int FLock(SafeFileHandle handle, int operation);

    [DllImport("System.Native", EntryPoint = "SystemNative_LStat", SetLastError = true)]
    private static extern int LStat([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out FileStatus status);

    [DllImport("System.Native", EntryPoint = "SystemNative_Stat", SetLastError = true)]
    private static extern int Stat([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out FileStatus status);

    [DllImport("System.Native", EntryPoint = "SystemNative_Link", SetLastError = true)]
    private static extern int Link([MarshalAs(UnmanagedType.LPUTF8Str)] string source,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string destination);
}
