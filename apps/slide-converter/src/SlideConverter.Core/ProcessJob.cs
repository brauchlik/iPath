using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SlideConverter;

/// <summary>
/// Windows: puts every engine process into one job that is killed when the converter's last handle to it closes,
/// which includes the converter being killed or crashing. Without it, vips or Java would keep running and keep
/// writing a partial file after the app is gone. Elsewhere this does nothing (the process tree is killed on cancel).
/// </summary>
public static class ProcessJob
{
    private static readonly object Gate = new();
    private static nint _job;
    private static bool _failed;

    public static void TryAssign(Process process)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        try
        {
            Assign(process);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or DllNotFoundException or EntryPointNotFoundException)
        {
            // A process that already ended, or a system that refuses the job: the conversion goes on without the safety net.
        }
    }

    [SupportedOSPlatform("windows")]
    private static void Assign(Process process)
    {
        lock (Gate)
        {
            if (_job == 0 && !_failed)
            {
                _job = Create();
                _failed = _job == 0;
            }
            if (_job != 0)
            {
                _ = AssignProcessToJobObject(_job, process.Handle);
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static nint Create()
    {
        var job = CreateJobObjectW(0, null);
        if (job == 0)
        {
            return 0;
        }
        var info = new JobObjectExtendedLimitInformation();
        info.Basic.LimitFlags = KillOnJobClose;
        var size = Marshal.SizeOf<JobObjectExtendedLimitInformation>();
        var ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(info, ptr, false);
            if (!SetInformationJobObject(job, ExtendedLimitInformationClass, ptr, (uint)size))
            {
                CloseHandle(job);
                return 0;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
        return job;
    }

    private const uint KillOnJobClose = 0x2000;
    private const int ExtendedLimitInformationClass = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformation
    {
        public JobObjectBasicLimitInformation Basic;
        public IoCounters Io;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateJobObjectW(nint attributes, string? name);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(nint job, int infoClass, nint info, uint size);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(nint job, nint process);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
}
