using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace HereSprint;

internal static class ChildProcesses
{
    private static readonly Lazy<SafeFileHandle> Job = new(Create);

    [StructLayout(LayoutKind.Sequential)]
    private struct Limit
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public UIntPtr WorkingMin, WorkingMax;
        public uint ProcessCount;
        public UIntPtr Affinity;
        public uint Priority, Scheduling;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimit
    {
        public Limit Limit;
        public ulong ReadOperations, WriteOperations, OtherOperations, BytesRead, BytesWritten, BytesOther;
        public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateJobObject(IntPtr security, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, ref ExtendedLimit limit, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    private static SafeFileHandle Create()
    {
        var handle = CreateJobObject(IntPtr.Zero, null);
        var limit = new ExtendedLimit { Limit = new Limit { Flags = 0x2000 } };
        if (handle.IsInvalid || !SetInformationJobObject(handle, 9, ref limit, (uint)Marshal.SizeOf<ExtendedLimit>()))
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error);
        }
        return handle;
    }

    public static void Attach(Process process)
    {
        if (!AssignProcessToJobObject(Job.Value, process.SafeHandle) && !process.HasExited)
        {
            Inference.Stop(process);
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not manage the inference process.");
        }
    }
}
