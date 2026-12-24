using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MediaSorter.Core.Tools;

public static class LowPriority
{
    private const int ProcessIoPriority = 33;
    private const int VeryLowIo = 0;
    private const int MaxCores = 2;

    public static void Apply()
    {
        if (!OperatingSystem.IsWindows())
            return;
        try
        {
            using var process = Process.GetCurrentProcess();
            process.PriorityClass = ProcessPriorityClass.Idle;
            process.ProcessorAffinity = LastCores((long)process.ProcessorAffinity);
            int priority = VeryLowIo;
            _ = NtSetInformationProcess(process.Handle, ProcessIoPriority, ref priority, sizeof(int));
        }
        catch (Win32Exception ex)
        {
            Trace.TraceWarning($"Could not lower the priority: {ex.Message}");
        }
    }

    public static IDisposable? Borrow()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        using var process = Process.GetCurrentProcess();
        if (process.PriorityClass != ProcessPriorityClass.Normal)
            return null;
        process.PriorityClass = ProcessPriorityClass.BelowNormal;
        return new NormalAgain();
    }

    private sealed class NormalAgain : IDisposable
    {
        public void Dispose()
        {
            using var process = Process.GetCurrentProcess();
            process.PriorityClass = ProcessPriorityClass.Normal;
        }
    }

    private static nint LastCores(long available)
    {
        long mask = 0;
        for (int bit = 63, picked = 0; bit >= 0 && picked < MaxCores; bit--)
        {
            if ((available & (1L << bit)) == 0)
                continue;
            mask |= 1L << bit;
            picked++;
        }
        return (nint)mask;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtSetInformationProcess(IntPtr process, int informationClass, ref int information, int length);
}
