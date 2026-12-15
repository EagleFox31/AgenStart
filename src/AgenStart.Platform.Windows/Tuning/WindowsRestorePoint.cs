using System.Runtime.InteropServices;
using AgenStart.Tuning;

namespace AgenStart.Platform.Windows.Tuning;

/// <summary>
/// System Restore point through SRSetRestorePointW (design §7.4). It never enables protection and never touches
/// the creation frequency: when Windows refuses, the caller tells the user and asks before going on.
/// </summary>
public sealed class WindowsRestorePoint : IRestorePoint
{
    private const int BeginSystemChange = 100;
    private const int EndSystemChange = 101;
    private const int ModifySettings = 12;
    private const int NoError = 0;

    public bool TryCreate(string description)
    {
        ArgumentException.ThrowIfNullOrEmpty(description);
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            var begin = new RestorePointInfo { EventType = BeginSystemChange, RestorePointType = ModifySettings, Description = description };
            if (!SetRestorePoint(ref begin, out var status) || status.Status != NoError)
            {
                return false;
            }

            // Within 24 h of another point Windows keeps that one and still reports success: it predates the change too.
            var end = new RestorePointInfo { EventType = EndSystemChange, RestorePointType = ModifySettings, SequenceNumber = status.SequenceNumber, Description = description };
            return SetRestorePoint(ref end, out var closed) && closed.Status == NoError;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            // Server SKUs and stripped images ship without System Restore.
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1, CharSet = CharSet.Unicode)]
    private struct RestorePointInfo
    {
        public int EventType;
        public int RestorePointType;
        public long SequenceNumber;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string Description;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct StateManagerStatus
    {
        public int Status;
        public long SequenceNumber;
    }

    [DllImport("srclient.dll", EntryPoint = "SRSetRestorePointW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetRestorePoint(ref RestorePointInfo info, out StateManagerStatus status);
}
