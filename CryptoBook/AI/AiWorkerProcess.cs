using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace CryptoBook.AI;

/// <summary>One owned native engine. Generation stops cooperatively, with a forced-stop fallback.</summary>
internal sealed class AiWorkerProcess : IAiWorkerSession
{
    private readonly Func<AiResourceSnapshot> readResources;
    private readonly string? exitLogPath;
    internal AiWorkerProcess() : this(AiResourceSnapshot.Read) { }
    internal AiWorkerProcess(Func<AiResourceSnapshot> readResources, string? exitLogPath = null)
    {
        this.readResources = readResources;
        this.exitLogPath = exitLogPath;
    }
    private Process? process;
    private SafeFileHandle? job;
    private readonly object sync = new();
    public bool IsAlive { get { lock(sync) return process is { HasExited: false }; } }
    internal int? ProcessId { get { lock(sync) return process?.Id; } }

    public async Task<AiModelInspection?> ExecuteAsync(AiWorkerRequest request, Action<string> onText,
        IProgress<float>? progress, CancellationToken cancellationToken, Action<string>? onReasoning = null,
        Action<AiTokenUsage>? onUsage = null, Action<AiPerformanceMeasurement>? onMeasurement = null)
    {
        if(cancellationToken.IsCancellationRequested && request.Command == "generate" && IsAlive)
            throw new AiWorkerCancelledException(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        Process current;
        lock(sync)
        {
            if(process is null)
            {
                string path = Environment.ProcessPath!;
                if(!string.Equals(Path.GetFileNameWithoutExtension(path), "CryptoBook", StringComparison.OrdinalIgnoreCase))
                    path = Path.Combine(AppContext.BaseDirectory, "CryptoBook.exe");
                var start = new ProcessStartInfo(path)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
                };
                start.ArgumentList.Add("--ai-worker");
                job = CreateJobObject(IntPtr.Zero, null);
                if(job.IsInvalid) throw new AiWorkerException("JobCreate");
                var limits = new JobLimits { Basic = new() { LimitFlags = 0x2000 } }; // KILL_ON_JOB_CLOSE
                if(!SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf<JobLimits>()))
                { job.Dispose(); job = null; throw new AiWorkerException("JobConfigure"); }
                try
                {
                    process = Process.Start(start) ?? throw new AiWorkerException("ProcessStart");
                    if(!AssignProcessToJobObject(job, process.Handle)) throw new AiWorkerException("JobAssign");
                    // Native assertions use stderr. Drain without retaining or persisting model/request data.
                    _ = DrainAsync(process.StandardError);
                }
                catch(Exception error)
                {
                    Stop();
                    if(error is AiWorkerException) throw;
                    throw new AiWorkerException("ProcessStart");
                }
            }
            current = process;
        }
        using var watchStop = new CancellationTokenSource();
        int resourceFailure = 0;
        bool cpuLimited = false;
        Task watch = Task.CompletedTask;
        try
        {
            bool protect = request.ProtectResources || request.Command == "benchmark" || request.Options.PerformanceBoost;
            if(request.Options.PerformanceBoost && !AiPerformancePolicy.IsAllowed(request.Settings, readResources()))
                throw new AiException("AI.PerformanceConsentRequired");
            if(protect)
            {
                var resources = readResources();
                if(!resources.HasHeadroom || resources.CommitLimit < 512L * 1024 * 1024)
                    throw new AiException("AI.ResourcePressure");
                lock(sync)
                {
                    if(job is null || job.IsClosed) throw new OperationCanceledException(cancellationToken);
                    current.Refresh();
                    var limits = new JobLimits { Basic = new() { LimitFlags = 0x2000 | 0x100 },
                        // Existing weights already consume system commit. Limit only additional allocations by free headroom.
                        ProcessMemory = (UIntPtr)(ulong)resources.ProcessCommitLimit(current.PrivateMemorySize64) };
                    if(!SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf<JobLimits>()))
                        throw new AiException("AI.ResourceGuardUnavailable");
                    if(request.Options.PerformanceBoost)
                    {
                        var cpu = new CpuLimits { Flags = 0x1 | 0x4, Rate = 8000 };
                        if(!SetInformationJobObject(job, 15, ref cpu, Marshal.SizeOf<CpuLimits>()))
                            throw new AiException("AI.ResourceGuardUnavailable");
                        cpuLimited = true;
                    }
                }
                watch = WatchResourcesAsync();
            }
            try
            {
                return await AiWorkerRequestExchange.ExecuteAsync(current.StandardInput.BaseStream,
                    current.StandardOutput.BaseStream, request, Stop, onText, progress, cancellationToken,
                    onReasoning, onUsage, onMeasurement).ConfigureAwait(false);
            }
            catch(EndOfStreamException)
            {
                await current.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                throw WorkerDisconnected();
            }
        }
        catch(AiException error) when(error.ResourceKey is "AI.ResourcePressure" or "AI.ResourceGuardUnavailable" or "AI.PerformanceConsentRequired")
        { Stop(); throw; }
        catch(Exception) when(Volatile.Read(ref resourceFailure) != 0 && !cancellationToken.IsCancellationRequested)
        { throw new AiException(Volatile.Read(ref resourceFailure) == 2 ? "AI.PerformancePowerChanged" : "AI.ResourcePressure"); }
        catch(Exception error) when(error is IOException or JsonException or ObjectDisposedException or InvalidOperationException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw WorkerDisconnected();
        }
        finally
        {
            watchStop.Cancel();
            await watch.ConfigureAwait(false);
            lock(sync)
            {
                if(cpuLimited && job is { IsClosed: false })
                {
                    // CpuRate must be nonzero even when ControlFlags disables rate control.
                    var cpu = new CpuLimits { Rate = 10000 };
                    if(!SetInformationJobObject(job, 15, ref cpu, Marshal.SizeOf<CpuLimits>()))
                    { Stop(); throw new AiException("AI.ResourceGuardUnavailable"); }
                }
            }
        }

        AiWorkerException WorkerDisconnected()
        {
            int exitCode;
            bool unexpected;
            lock(sync)
            {
                if(process != current || !current.HasExited)
                    return new AiWorkerException("ConnectionLost");
                exitCode = current.ExitCode;
                unexpected = exitCode != 0 && job is { IsClosed: false };
            }

            string code = $"0x{unchecked((uint)exitCode):X8}";
            if(unexpected && !cancellationToken.IsCancellationRequested && Volatile.Read(ref resourceFailure) == 0)
                WriteUnexpectedExit(request, code);
            return new AiWorkerException(code);
        }

        async Task WatchResourcesAsync()
        {
            try
            {
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(200));
                while(await timer.WaitForNextTickAsync(watchStop.Token).ConfigureAwait(false))
                {
                    var snapshot = readResources();
                    int failure = !snapshot.HasHeadroom ? 1 : request.Options.PerformanceBoost &&
                        request.Settings.BoostOnlyOnAc && !snapshot.OnAc ? 2 : 0;
                    if(failure == 0) continue;
                    Interlocked.Exchange(ref resourceFailure, failure);
                    Stop(); return;
                }
            }
            catch(OperationCanceledException) when(watchStop.IsCancellationRequested) { }
        }
    }

    private void WriteUnexpectedExit(AiWorkerRequest request, string exitCode)
    {
        try
        {
            string path = exitLogPath ?? Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData), "CryptoBook", "Logs", "ai-worker.log");
            string phase = request.Command is "inspect" or "load" or "probe" or "generate" or "benchmark" or "reset"
                ? request.Command : "unknown";
            string backend = phase == "inspect" || request.Options.CpuBackend ? "CPU" : "Vulkan";
            string entry = $"{DateTimeOffset.Now:O} version={typeof(AiWorkerProcess).Assembly.GetName().Version} " +
                $"phase={phase} exitCode={exitCode} backend={backend} context={request.Options.ContextLength} " +
                $"gpuLayers={request.Options.GpuLayers}";
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, entry + Environment.NewLine);
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException)
        { Trace.TraceWarning("Could not write AI worker exit diagnostics (0x{0:X8}).", error.HResult); }
    }

    private static async Task DrainAsync(StreamReader reader)
    {
        char[] buffer = new char[2048];
        try { while(await reader.ReadAsync(buffer).ConfigureAwait(false) > 0) Array.Clear(buffer); }
        catch(Exception error) when(error is IOException or ObjectDisposedException) { }
        finally { Array.Clear(buffer); }
    }
    public void Stop()
    {
        lock(sync)
        {
            // Closing the job also kills descendants, including on abrupt application shutdown.
            job?.Dispose(); job = null;
            if(process is not null)
            {
                try { if(!process.HasExited) process.Kill(entireProcessTree: true); }
                catch(Exception error) when(error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                // Do not Dispose a Process while ExecuteAsync is reading its pipes/exit code.
            }
        }
    }
    public void Dispose()
    {
        Stop();
        lock(sync) { process?.Dispose(); process = null; }
    }
    public async Task StopAsync()
    {
        Process? current;
        lock(sync) current = process;
        Stop();
        if(current is null) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try { await current.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
        catch(OperationCanceledException) { throw new AiWorkerException("WorkerStopTimeout"); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long ProcessUserTime, JobUserTime;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits
    {
        public BasicLimits Basic;
        public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
        public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct CpuLimits { public uint Flags, Rate; }
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int type, ref CpuLimits limits, int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int type, ref JobLimits limits, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
}
