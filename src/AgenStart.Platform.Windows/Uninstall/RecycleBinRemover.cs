using System.Runtime.InteropServices;
using System.Security;
using AgenStart.Uninstall;
using Microsoft.Win32;

namespace AgenStart.Platform.Windows.Uninstall;

/// <summary>
/// Sends one path to the Recycle Bin with the shell's <c>IFileOperation</c>. The shell silently
/// deletes for good an item it cannot recycle (too large, no Recycle Bin on the volume) when
/// confirmations are off, so a progress sink vetoes every delete that is not a recycle: such an
/// item is reported <see cref="RecycleStatus.NotRecyclable"/> and stays where it is.
/// </summary>
public sealed class RecycleBinRemover : ILeftoverRemover
{
    private const uint FofSilent = 0x0004;
    private const uint FofNoConfirmation = 0x0010;
    private const uint FofAllowUndo = 0x0040;
    private const uint FofNoErrorUi = 0x0400;
    private const uint FofxRecycleOnDelete = 0x00080000;
    private const uint FofxEarlyFailure = 0x00100000;
    public const uint OperationFlags = FofSilent | FofNoConfirmation | FofAllowUndo | FofNoErrorUi | FofxRecycleOnDelete | FofxEarlyFailure;

    /// <summary>TSF_DELETE_RECYCLE_IF_POSSIBLE: the shell will recycle this item rather than delete it.</summary>
    public const uint DeleteRecycleIfPossible = 0x80;

    internal const int Aborted = unchecked((int)0x80004004);

    /// <summary>A delete the shell announces without the recycle flag would be permanent: refuse it.</summary>
    public static bool ShouldVeto(uint preDeleteFlags) => (preDeleteFlags & DeleteRecycleIfPossible) == 0;

    public long? RecycleCapacityBytes(string path)
    {
        if (!OperatingSystem.IsWindows() || Path.GetPathRoot(path) is not { Length: > 0 } root)
        {
            return null;
        }

        var volume = new char[64];
        if (!GetVolumeNameForVolumeMountPointW(Path.TrimEndingDirectorySeparator(root) + "\\", volume, (uint)volume.Length))
        {
            return null;
        }

        // "\\?\Volume{GUID}\" -> "{GUID}", the key Explorer keeps per volume.
        var name = new string(volume).TrimEnd('\0');
        var start = name.IndexOf('{', StringComparison.Ordinal);
        var end = name.IndexOf('}', StringComparison.Ordinal);
        if (start < 0 || end < start)
        {
            return null;
        }

        int? maxMegabytes;
        int? nuke;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + name[start..(end + 1)], writable: false);
            maxMegabytes = key?.GetValue("MaxCapacity") as int?;
            nuke = key?.GetValue("NukeOnDelete") as int?;
        }
        catch (Exception exception) when (exception is SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }

        var info = new ShQueryRbInfo { Size = Marshal.SizeOf<ShQueryRbInfo>() };
        var used = SHQueryRecycleBinW(root, ref info) == 0 ? info.TotalBytes : (long?)null;
        return Capacity(maxMegabytes, nuke, used);
    }

    /// <summary>Room left in one volume's Recycle Bin; <c>null</c> when it is unknown or off.</summary>
    public static long? Capacity(int? maxMegabytes, int? nukeOnDelete, long? usedBytes) =>
        maxMegabytes is > 0 && nukeOnDelete is not 1 && usedBytes is { } used
            ? Math.Max(0, (maxMegabytes.Value * 1024L * 1024L) - used)
            : null;

    public Task<RecycleResult> RecycleAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult(new RecycleResult(RecycleStatus.Failed, "The Recycle Bin is only available on Windows."));
        }

        if (!File.Exists(path) && !Directory.Exists(path))
        {
            return Task.FromResult(new RecycleResult(RecycleStatus.NotFound, "The item is already gone."));
        }

        // The shell's file operation is an STA object: it runs on a thread of its own.
        var completion = new TaskCompletionSource<RecycleResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                completion.SetResult(OperatingSystem.IsWindows() ? Recycle(path) : new RecycleResult(RecycleStatus.Failed, "Windows only."));
            }
            catch (Exception exception) when (exception is COMException or InvalidCastException or UnauthorizedAccessException or IOException)
            {
                completion.SetResult(new RecycleResult(RecycleStatus.Failed, exception.Message));
            }
        })
        { IsBackground = true, Name = "AgenStart recycle" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static RecycleResult Recycle(string path)
    {
        var shellItemId = typeof(IShellItem).GUID;
        Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, IntPtr.Zero, ref shellItemId, out var item));
        var operation = (IFileOperation)new FileOperation();
        try
        {
            var sink = new RecycleOnlySink();
            operation.SetOperationFlags(OperationFlags);
            operation.DeleteItem(item, sink);
            var hr = operation.PerformOperations();
            if (sink.Vetoed)
            {
                return new RecycleResult(RecycleStatus.NotRecyclable, "Windows could only delete this item for good, so it was left in place.");
            }

            if (hr < 0 || operation.GetAnyOperationsAborted())
            {
                return new RecycleResult(RecycleStatus.Failed, hr < 0 ? Marshal.GetExceptionForHR(hr)?.Message ?? $"0x{hr:X8}" : "The move was interrupted.");
            }

            return File.Exists(path) || Directory.Exists(path)
                ? new RecycleResult(RecycleStatus.Failed, "The item is still in place.")
                : new RecycleResult(RecycleStatus.Recycled, "Moved to the Recycle Bin.");
        }
        finally
        {
            Marshal.ReleaseComObject(operation);
            Marshal.ReleaseComObject(item);
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct ShQueryRbInfo
    {
        public int Size;
        public long TotalBytes;
        public long ItemCount;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, [Out] char[] volumeName, uint length);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBinW(string rootPath, ref ShQueryRbInfo info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid riid, out IShellItem item);

    [ComImport]
    [Guid("3ad05575-8857-4850-9277-11b85bdb8e09")]
    private class FileOperation;

    [ComImport]
    [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellItem;

    [ComImport]
    [Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFileOperation
    {
        uint Advise(IFileOperationProgressSink sink);

        void Unadvise(uint cookie);

        void SetOperationFlags(uint flags);

        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);

        void SetProgressDialog(IntPtr dialog);

        void SetProperties(IntPtr properties);

        void SetOwnerWindow(IntPtr owner);

        void ApplyPropertiesToItem(IShellItem item);

        void ApplyPropertiesToItems(IntPtr items);

        void RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string newName, IFileOperationProgressSink? sink);

        void RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string newName);

        void MoveItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName, IFileOperationProgressSink? sink);

        void MoveItems(IntPtr items, IShellItem destination);

        void CopyItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName, IFileOperationProgressSink? sink);

        void CopyItems(IntPtr items, IShellItem destination);

        void DeleteItem(IShellItem item, IFileOperationProgressSink? sink);

        void DeleteItems(IntPtr items);

        void NewItem(IShellItem folder, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string? template, IFileOperationProgressSink? sink);

        [PreserveSig]
        int PerformOperations();

        [return: MarshalAs(UnmanagedType.Bool)]
        bool GetAnyOperationsAborted();
    }

    [ComImport]
    [Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFileOperationProgressSink
    {
        void StartOperations();

        void FinishOperations(int result);

        void PreRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string? newName);

        void PostRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string? newName, int result, IShellItem? created);

        void PreMoveItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName);

        void PostMoveItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName, int result, IShellItem? created);

        void PreCopyItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName);

        void PostCopyItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName, int result, IShellItem? created);

        [PreserveSig]
        int PreDeleteItem(uint flags, IShellItem item);

        void PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? created);

        void PreNewItem(uint flags, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? newName);

        void PostNewItem(uint flags, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? newName, [MarshalAs(UnmanagedType.LPWStr)] string? template, uint attributes, int result, IShellItem? created);

        void UpdateProgress(uint total, uint done);

        void ResetTimer();

        void PauseTimer();

        void ResumeTimer();
    }

    private sealed class RecycleOnlySink : IFileOperationProgressSink
    {
        public bool Vetoed { get; private set; }

        public int PreDeleteItem(uint flags, IShellItem item)
        {
            if (!ShouldVeto(flags))
            {
                return 0;
            }

            Vetoed = true;
            return Aborted;
        }

        public void StartOperations()
        {
        }

        public void FinishOperations(int result)
        {
        }

        public void PreRenameItem(uint flags, IShellItem item, string? newName)
        {
        }

        public void PostRenameItem(uint flags, IShellItem item, string? newName, int result, IShellItem? created)
        {
        }

        public void PreMoveItem(uint flags, IShellItem item, IShellItem destination, string? newName)
        {
        }

        public void PostMoveItem(uint flags, IShellItem item, IShellItem destination, string? newName, int result, IShellItem? created)
        {
        }

        public void PreCopyItem(uint flags, IShellItem item, IShellItem destination, string? newName)
        {
        }

        public void PostCopyItem(uint flags, IShellItem item, IShellItem destination, string? newName, int result, IShellItem? created)
        {
        }

        public void PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? created)
        {
        }

        public void PreNewItem(uint flags, IShellItem folder, string? newName)
        {
        }

        public void PostNewItem(uint flags, IShellItem folder, string? newName, string? template, uint attributes, int result, IShellItem? created)
        {
        }

        public void UpdateProgress(uint total, uint done)
        {
        }

        public void ResetTimer()
        {
        }

        public void PauseTimer()
        {
        }

        public void ResumeTimer()
        {
        }
    }
}
