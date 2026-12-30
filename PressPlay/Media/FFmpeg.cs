using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using PressPlay.Common;

namespace PressPlay.Media;

/// <summary>Finds and runs ffmpeg and ffprobe.</summary>
public static partial class FFmpeg
{
    public const string DownloadPage = "https://ffmpeg.org/download.html";

    public static string? FfmpegPath { get; private set; }
    public static string? FfprobePath { get; private set; }
    public static bool IsAvailable => FfmpegPath is not null && FfprobePath is not null;

    public static event Action? Changed;

    /// <summary>
    /// Looks in the folder chosen by the user, next to the program, in the roaming folder, on the PATH and
    /// in the usual install locations. A folder only counts if both programs are really in it.
    /// </summary>
    public static bool Locate(string? preferredFolder = null)
    {
        foreach (var folder in CandidateFolders(preferredFolder))
            if (TryUse(folder))
                return true;

        FfmpegPath = FfprobePath = null;
        Log.Warn("ffmpeg was not found.");
        Changed?.Invoke();
        return false;
    }

    public static bool TryUse(string folder)
    {
        try
        {
            foreach (var candidate in new[] { Path.GetFullPath(folder), Path.GetFullPath(Path.Combine(folder, "bin")) })
            {
                var ffmpeg = Path.Combine(candidate, "ffmpeg.exe");
                var ffprobe = Path.Combine(candidate, "ffprobe.exe");
                if (!File.Exists(ffmpeg) || !File.Exists(ffprobe))
                    continue;

                FfmpegPath = ffmpeg;
                FfprobePath = ffprobe;
                Log.Info($"Using ffmpeg from {candidate}");
                Changed?.Invoke();
                return true;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // PATH entries can contain anything.
        }
        return false;
    }

    private static IEnumerable<string> CandidateFolders(string? preferred)
    {
        if (!string.IsNullOrWhiteSpace(preferred))
            yield return preferred;
        yield return Path.Combine(AppContext.BaseDirectory, "ffmpeg");
        yield return Path.Combine(AppPaths.Roaming, "FFmpeg");
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            yield return folder.Trim('"');
        yield return @"C:\ffmpeg";
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ffmpeg");
    }

    public static ProcessStartInfo StartInfo(string executable, IEnumerable<string> arguments, bool redirectInput = false, bool redirectOutput = true)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = redirectOutput,
            RedirectStandardInput = redirectInput,
            StandardErrorEncoding = Encoding.UTF8
        };
        if (redirectOutput)
            info.StandardOutputEncoding = Encoding.UTF8;
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);
        return info;
    }

    /// <summary>First line of what ffmpeg says about itself, without the copyright.</summary>
    public static async Task<string> VersionAsync()
    {
        if (FfmpegPath is not { } ffmpeg)
            return "";
        var output = (await RunAsync(ffmpeg, new[] { "-version" })).Output;
        var line = output.Split('\n')[0].Trim();
        int end = line.IndexOf("Copyright", StringComparison.OrdinalIgnoreCase);
        line = (end > 0 ? line[..end] : line).Trim();
        return line.StartsWith("ffmpeg version ", StringComparison.OrdinalIgnoreCase) ? "FFmpeg " + line["ffmpeg version ".Length..] : line;
    }

    private static (string Ffmpeg, HashSet<string> Names)? _filters;

    /// <summary>Small builds of ffmpeg leave out some filters.</summary>
    public static bool HasFilter(string name)
    {
        if (FfmpegPath is not { } ffmpeg)
            return false;
        if (_filters is not { } known || known.Ffmpeg != ffmpeg)
        {
            var output = Task.Run(() => RunAsync(ffmpeg, new[] { "-hide_banner", "-filters" })).GetAwaiter().GetResult().Output;
            var names = output.Split('\n').Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(p => p.Length > 2 && p[2].Contains("->")).Select(p => p[1]).ToHashSet();
            _filters = known = (ffmpeg, names);
        }
        return known.Names.Contains(name);
    }

    public static string RequireFfmpeg() => FfmpegPath ?? throw new FFmpegException("FFmpeg not found. Set its folder in Preferences.");
    public static string RequireFfprobe() => FfprobePath ?? throw new FFmpegException("FFmpeg not found. Set its folder in Preferences.");

    /// <summary>Runs to the end and returns what it printed. Cancelling kills the process.</summary>
    public static async Task<ProcessResult> RunAsync(string executable, IEnumerable<string> arguments, CancellationToken cancellation = default, Action<string>? onErrorLine = null, ProcessPriorityClass priority = ProcessPriorityClass.Normal)
    {
        using var process = new Process { StartInfo = StartInfo(executable, arguments) };
        var errors = new StringBuilder();
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null)
                return;
            lock (errors)
                if (errors.Length < 64 * 1024)
                    errors.AppendLine(e.Data);
            onErrorLine?.Invoke(e.Data);
        };

        cancellation.ThrowIfCancellationRequested();
        process.Start();
        ChildProcesses.Track(process);
        TrySetPriority(process, priority);
        process.BeginErrorReadLine();

        try
        {
            var output = await process.StandardOutput.ReadToEndAsync(cancellation).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellation).ConfigureAwait(false);
            lock (errors)
                return new ProcessResult(process.ExitCode, output, errors.ToString());
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            throw;
        }
    }

    public static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // Already gone.
        }
    }

    public static void TrySetPriority(Process process, ProcessPriorityClass priority)
    {
        try
        {
            if (priority != ProcessPriorityClass.Normal)
                process.PriorityClass = priority;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // It finished before we got to it.
        }
    }

    private static readonly string[] Telling = { "error", "invalid", "no such", "denied", "not support", "no space", "unrecognized", "unknown", "cannot", "can't", "failed", "not found" };

    /// <summary>What ffmpeg adds after the real reason.</summary>
    private static readonly string[] Aftermath =
    {
        "Error splitting the argument list", "Error parsing options", "Error opening output file", "Error opening input files", "Conversion failed", "Error while opening encoder",
        "Error initializing output", "Task finished with error", "Terminating thread", "Nothing was written", "Could not open encoder before EOF", "Error while filtering", "Error sending frames"
    };

    /// <summary>The line of an ffmpeg log that explains a failure.</summary>
    public static string Explain(string log)
    {
        var lines = log.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var telling = lines.Where(l => Telling.Any(w => l.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        var line = telling.LastOrDefault(l => !Aftermath.Any(a => l.Contains(a, StringComparison.OrdinalIgnoreCase))) ?? telling.LastOrDefault() ?? lines.LastOrDefault();
        // "[h264_nvenc @ 000001f8e7dfb880] …" means nothing to anybody.
        return line is null ? "Unknown error" : AddressPrefix().Replace(line, "");
    }

    [GeneratedRegex(@"^(\[[^\]]*@ [0-9a-fA-F]+\]\s*)+")]
    private static partial Regex AddressPrefix();
}

public sealed class FFmpegException(string message, string log = "") : Exception(message)
{
    public string Log { get; } = log;
}

public sealed record ProcessResult(int ExitCode, string Output, string Errors)
{
    public bool Succeeded => ExitCode == 0;

    public ProcessResult ThrowIfFailed(string what) =>
        Succeeded ? this : throw new FFmpegException($"{what}: {FFmpeg.Explain(Errors)}", Errors);
}

/// <summary>Ties helper processes to this one, so a crash never leaves an ffmpeg running in the background.</summary>
internal static class ChildProcesses
{
    private static readonly IntPtr Job = CreateJob();

    public static void Track(Process process)
    {
        try
        {
            if (Job != IntPtr.Zero)
                AssignProcessToJobObject(Job, process.Handle);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // It finished before we got to it.
        }
    }

    private static IntPtr CreateJob()
    {
        var job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero)
            return IntPtr.Zero;

        var info = new ExtendedLimitInformation { Basic = { LimitFlags = 0x2000 } }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        SetInformationJobObject(job, 9, ref info, Marshal.SizeOf<ExtendedLimitInformation>());
        return job;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll")]
    private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimitInformation info, int length);

    [DllImport("kernel32.dll")]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimitInformation
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimitInformation
    {
        public BasicLimitInformation Basic;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }
}
