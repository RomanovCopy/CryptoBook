using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

using CryptoBook.DTO;
using CryptoBook.Interfaces;

namespace CryptoBook.Services;

/// <summary>
/// Optional ADB transport. It is useful for development and power users; the
/// provider contract also permits a WPD/MTP transport for ordinary users.
/// </summary>
public sealed class AdbAndroidStorageBridge: IAndroidStorageBridge
{
    private readonly string? _adbExecutable;
    private readonly Func<ProcessStartInfo, CancellationToken, Task<ProcessResult>> _executeAsync;

    public AdbAndroidStorageBridge() : this(ResolveAdbExecutable(), ExecuteAsync)
    {
    }

    internal AdbAndroidStorageBridge(
        string? adbExecutable,
        Func<ProcessStartInfo, CancellationToken, Task<ProcessResult>> executeAsync)
    {
        _adbExecutable = adbExecutable;
        _executeAsync = executeAsync;
    }

    public async Task<IReadOnlyList<AndroidDeviceInfo>> GetDevicesAsync(
        CancellationToken cancellationToken = default)
    {
        if(_adbExecutable is null)
            return Array.Empty<AndroidDeviceInfo>();

        ProcessResult result;
        try
        {
            result = await RunAsync(["devices", "-l"], cancellationToken);
        }
        catch(System.ComponentModel.Win32Exception)
        {
            return Array.Empty<AndroidDeviceInfo>();
        }

        if(result.ExitCode != 0)
            return Array.Empty<AndroidDeviceInfo>();

        var devices = new List<AndroidDeviceInfo>();
        foreach(string rawLine in result.StandardOutput.Split(
            new[] { '\r', '\n' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if(rawLine.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase) ||
               rawLine.StartsWith('*'))
                continue;

            string[] fields = rawLine.Split(
                new[] { ' ', '\t' },
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if(fields.Length < 2)
                continue;

            string serial = fields[0];
            AndroidDeviceState state = fields[1] switch
            {
                "device" => AndroidDeviceState.Online,
                "offline" => AndroidDeviceState.Offline,
                "unauthorized" => AndroidDeviceState.Unauthorized,
                _ => AndroidDeviceState.Unknown
            };
            var properties = fields.Skip(2)
                .Select(field => field.Split(':', 2))
                .Where(parts => parts.Length == 2)
                .ToDictionary(parts => parts[0], parts => parts[1], StringComparer.OrdinalIgnoreCase);
            properties.TryGetValue("model", out string? model);
            properties.TryGetValue("product", out string? product);
            properties.TryGetValue("transport_id", out string? transportId);
            string displayName = string.IsNullOrWhiteSpace(model)
                ? serial
                : model.Replace('_', ' ');
            devices.Add(new AndroidDeviceInfo(
                serial,
                displayName,
                state,
                product,
                model,
                transportId));
        }
        return devices;
    }

    public async Task<AndroidRemoteEntry?> GetMetadataAsync(
        string serial,
        string objectId,
        CancellationToken cancellationToken = default)
    {
        // A transport or stat error is not proof that a destination name is free.
        string path = Quote(objectId);
        int separator = objectId.LastIndexOf('/');
        string parent = Quote(separator > 0 ? objectId[..separator] : "/");
        string script = $"if [ -e {path} ] || [ -L {path} ]; then stat -c '%F|%s|%Y' -- {path}; " +
            $"elif [ -d {parent} ] && [ -x {parent} ]; then echo missing; else exit 1; fi";
        ProcessResult result = await RunShellAsync(serial, script, cancellationToken);
        EnsureSuccess(result, "check Android storage item");
        if(result.StandardOutput.Trim() == "missing")
            return null;

        return ParseMetadata(objectId, result.StandardOutput.Trim());
    }

    private static AndroidRemoteEntry ParseMetadata(string objectId, string row)
    {
        string[] fields = row.Split('|');
        if(fields.Length != 3 || fields[0].Length == 0 ||
            !long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out long size))
            throw new IOException("Unable to read Android storage metadata.");
        bool isContainer = fields[0].Contains("directory", StringComparison.OrdinalIgnoreCase);
        DateTime? modified = long.TryParse(
            fields[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out long seconds)
                ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime
                : null;
        string path = objectId.TrimEnd('/');
        string name = path[(path.LastIndexOf('/') + 1)..];
        return new AndroidRemoteEntry(
            objectId,
            name,
            isContainer,
            isContainer ? 0 : size,
            modified,
            name.StartsWith('.'));
    }

    public async Task<IReadOnlyList<AndroidRemoteEntry>> GetChildrenAsync(
        string serial,
        string containerObjectId,
        CancellationToken cancellationToken = default)
    {
        // find batches paths as positional arguments. Keep names (including newlines)
        // NUL-delimited and emit one ordered block of stat rows for the same arguments.
        const string batch = """
            printf "%s\000" "$@" "" && stat -c "%F|%s|%Y" -- "$@" && printf "\000"
            """;
        string script = "find " + Quote(containerObjectId) +
            " -mindepth 1 -maxdepth 1 -exec sh -c " + Quote(batch) + " sh {} +";
        ProcessResult result = await RunShellAsync(serial, script, cancellationToken);
        // A file can disappear between find and stat. Retry a partial listing once
        // from scratch, never pairing the remaining rows with shifted names.
        if(result.ExitCode != 0 && result.StandardOutput.Contains('\0'))
            result = await RunShellAsync(serial, script, cancellationToken);
        EnsureSuccess(result, "enumerate Android storage");
        return ParseChildren(result.StandardOutput, cancellationToken);
    }

    internal static IReadOnlyList<AndroidRemoteEntry> ParseChildren(
        string output,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var entries = new List<AndroidRemoteEntry>();
        string[] fields = output.Split('\0');
        int index = 0;
        while(index < fields.Length - 1)
        {
            int first = index;
            while(index < fields.Length && fields[index].Length > 0)
                index++;
            if(index == first || index + 2 >= fields.Length)
                throw new IOException("Incomplete Android directory listing.");

            using var rows = new StringReader(fields[index + 1]);
            for(int i = first; i < index; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string row = rows.ReadLine() ?? throw new IOException("Missing Android metadata row.");
                entries.Add(ParseMetadata(fields[i], row));
            }
            if(rows.ReadLine() is not null)
                throw new IOException("Unexpected Android metadata row.");
            index += 2;
        }
        if(fields[^1].Length != 0)
            throw new IOException("Incomplete Android directory listing.");
        return entries;
    }

    public async Task PullAsync(
        string serial,
        string sourceObjectId,
        string localDestination,
        CancellationToken cancellationToken = default)
    {
        ProcessResult result = await RunAsync(
            ["-s", serial, "pull", sourceObjectId, localDestination],
            cancellationToken);
        EnsureSuccess(result, "pull from Android");
    }

    public async Task PushAsync(
        string serial,
        string localSource,
        string destinationObjectId,
        CancellationToken cancellationToken = default)
    {
        ProcessResult result = await RunAsync(
            ["-s", serial, "push", localSource, destinationObjectId],
            cancellationToken);
        EnsureSuccess(result, "push to Android");
    }

    public async Task DeleteAsync(
        string serial,
        string objectId,
        CancellationToken cancellationToken = default) => EnsureSuccess(
        await RunShellAsync(
            serial,
            "rm -rf -- " + Quote(objectId),
            cancellationToken),
        "delete Android object");

    public async Task CopyAsync(
        string serial,
        string sourceObjectId,
        string destinationObjectId,
        CancellationToken cancellationToken = default) => EnsureSuccess(
        await RunShellAsync(
            serial,
            "cp -R -- " + Quote(sourceObjectId) + " " + Quote(destinationObjectId),
            cancellationToken),
        "copy Android object");

    public async Task MoveAsync(
        string serial,
        string sourceObjectId,
        string destinationObjectId,
        CancellationToken cancellationToken = default) => EnsureSuccess(
        await RunShellAsync(
            serial,
            "mv -- " + Quote(sourceObjectId) + " " + Quote(destinationObjectId),
            cancellationToken),
        "move Android object");

    public async Task CreateContainerAsync(
        string serial,
        string objectId,
        CancellationToken cancellationToken = default) => EnsureSuccess(
        await RunShellAsync(
            serial,
            "mkdir -p -- " + Quote(objectId),
            cancellationToken),
        "create Android directory");

    private Task<ProcessResult> RunShellAsync(
        string serial,
        string script,
        CancellationToken cancellationToken) =>
        RunAsync(["-s", serial, "shell", script], cancellationToken);

    private Task<ProcessResult> RunAsync(
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var startInfo = new ProcessStartInfo
        {
            FileName = _adbExecutable ?? throw new NotSupportedException(
                "ADB was not found. Configure CRYPTOBOOK_ADB_PATH or bundle platform-tools."),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach(string argument in arguments)
            startInfo.ArgumentList.Add(argument);

        return _executeAsync(startInfo, cancellationToken);
    }

    private static async Task<ProcessResult> ExecuteAsync(
        ProcessStartInfo startInfo,
        CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = startInfo };
        process.Start();
        Task<string> outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch(OperationCanceledException)
        {
            // Do not let a canceled pull keep writing into a staging file during rollback.
            if(!process.HasExited) process.Kill();
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }
        return new ProcessResult(
            process.ExitCode,
            await outputTask,
            await errorTask);
    }

    private static void EnsureSuccess(ProcessResult result, string operation)
    {
        if(result.ExitCode == 0)
            return;
        string error = result.StandardError.Trim();
        if(error.Length == 0 && !result.StandardOutput.Contains('\0'))
            error = result.StandardOutput.Trim();
        if(error.Length == 0)
            error = $"ADB exit code {result.ExitCode}";
        throw new IOException($"Unable to {operation}: {error}");
    }

    private static string Quote(string value) =>
        "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    private static string? ResolveAdbExecutable()
    {
        string? configured = Environment.GetEnvironmentVariable("CRYPTOBOOK_ADB_PATH");
        if(!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
            return configured;
        string bundled = Path.Combine(AppContext.BaseDirectory, "platform-tools", "adb.exe");
        if(File.Exists(bundled))
            return bundled;

        string? environmentPath = Environment.GetEnvironmentVariable("PATH");
        foreach(string directory in (environmentPath ?? string.Empty).Split(
            Path.PathSeparator,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                string candidate = Path.Combine(directory, "adb.exe");
                if(File.Exists(candidate))
                    return candidate;
            }
            catch(ArgumentException)
            {
            }
        }
        return null;
    }

    internal sealed record ProcessResult(
        int ExitCode,
        string StandardOutput,
        string StandardError);
}
