using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Foldway.Core.Pipeline;

public sealed partial class JobObjectProcessRunner
{
    public sealed record ProcessRunResult(int ExitCode, string StandardError, string StandardOutput = "");

    public async Task<ProcessRunResult> RunAsync(
        string executablePath,
        IEnumerable<string> arguments,
        string? workingDirectory = null,
        Action<string>? onOutputLine = null,
        CancellationToken ct = default,
        bool captureStdOut = false)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory) ? Environment.CurrentDirectory : workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        foreach (var arg in arguments)
            startInfo.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        nint jobHandle = nint.Zero;

        try
        {
            jobHandle = CreateKillOnCloseJob();
            if (!process.Start())
                throw new InvalidOperationException($"Failed to start process: {executablePath}");

            if (jobHandle != nint.Zero)
                _ = AssignProcessToJobObject(jobHandle, process.Handle);

            var stderrBuffer = new List<string>();
            var stdoutBuffer = captureStdOut ? new List<string>() : null;
            var stdoutTask = PumpLinesAsync(process.StandardOutput, onOutputLine, stdoutBuffer, maxCaptureLines: 512, ct);
            var stderrTask = PumpLinesAsync(process.StandardError, onOutputLine, stderrBuffer, maxCaptureLines: 40, ct);

            await using var reg = ct.Register(() =>
            {
                try
                {
                    if (!process.HasExited)
                        process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // Best-effort kill.
                }
            });

            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);

            var stdout = stdoutBuffer is null ? string.Empty : string.Join(Environment.NewLine, stdoutBuffer);
            return new ProcessRunResult(process.ExitCode, string.Join(Environment.NewLine, stderrBuffer), stdout);
        }
        finally
        {
            if (jobHandle != nint.Zero)
                CloseHandle(jobHandle);
        }
    }

    private static async Task PumpLinesAsync(
        StreamReader reader,
        Action<string>? onLine,
        List<string>? capture,
        int maxCaptureLines,
        CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null)
                break;

            if (capture is not null && !string.IsNullOrWhiteSpace(line))
            {
                lock (capture)
                {
                    if (capture.Count < maxCaptureLines)
                        capture.Add(line);
                }
            }

            onLine?.Invoke(line);
        }
    }

    private static nint CreateKillOnCloseJob()
    {
        if (!OperatingSystem.IsWindows())
            return nint.Zero;

        var handle = CreateJobObjectW(nint.Zero, null);
        if (handle == nint.Zero)
            return nint.Zero;

        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
            {
                LimitFlags = JobObjectLimitKillOnJobClose
            }
        };

        var size = (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        if (!SetInformationJobObject(handle, JobObjectExtendedLimitInformation, ref info, size))
        {
            CloseHandle(handle);
            return nint.Zero;
        }

        return handle;
    }

    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateJobObjectW(nint lpJobAttributes, string? lpName);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(
        nint hJob,
        int jobObjectInformationClass,
        ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInformation,
        uint cbJobObjectInformationLength);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(nint hJob, nint hProcess);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint hObject);

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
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
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }
}
