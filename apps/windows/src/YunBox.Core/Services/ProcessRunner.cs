using System.Diagnostics;
using System.Text;
using YunBox.Core.Models;

namespace YunBox.Core.Services;

public sealed record ProcessOutput(byte[] Data, int ExitCode);

public static class ProcessRunner
{
    public const int DefaultOutputLimit = 64 * 1024 * 1024;
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(120);

    public static async Task<ProcessOutput> RunAsync(
        string executable,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        IReadOnlyDictionary<string, string>? environment = null,
        TimeSpan? timeout = null,
        int outputLimit = DefaultOutputLimit,
        byte[]? input = null,
        bool mergeStandardError = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workingDirectory) || !Directory.Exists(workingDirectory))
            throw new InspectionFailureException(
                InspectionFailureKind.Cli,
                Strings.Get($"工作目录不存在：{workingDirectory}", $"Working directory does not exist: {workingDirectory}"));

        var effectiveTimeout = timeout ?? DefaultTimeout;
        var psi = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = input is not null,
        };

        foreach (var arg in arguments)
            psi.ArgumentList.Add(arg);

        if (environment is not null)
        {
            psi.Environment.Clear();
            foreach (var (key, value) in environment)
                psi.Environment[key] = value;
        }

        using var process = new Process { StartInfo = psi };
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linkedCts.CancelAfter(effectiveTimeout);

        try
        {
            if (!process.Start())
                throw new InvalidOperationException($"Failed to start process: {executable}");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new InspectionFailureException(InspectionFailureKind.Cli, $"无法启动 {Path.GetFileName(executable)}：{ex.Message}");
        }

        using var buffer = new MemoryStream();
        var bufferLock = new object();
        var exceeded = 0;

        async Task DrainAsync(Stream stream, bool collect)
        {
            var chunk = new byte[16 * 1024];
            while (true)
            {
                int read;
                try
                {
                    read = await stream.ReadAsync(chunk, linkedCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                if (read == 0) break;
                if (!collect) continue;
                lock (bufferLock)
                {
                    if (buffer.Length + read > outputLimit)
                    {
                        Interlocked.Exchange(ref exceeded, 1);
                        TryKill(process);
                        return;
                    }
                    buffer.Write(chunk, 0, read);
                }
            }
        }

        var writeTask = Task.CompletedTask;
        if (input is not null)
        {
            writeTask = Task.Run(async () =>
            {
                try
                {
                    await process.StandardInput.BaseStream.WriteAsync(input, linkedCts.Token).ConfigureAwait(false);
                    await process.StandardInput.BaseStream.FlushAsync(linkedCts.Token).ConfigureAwait(false);
                }
                catch
                {
                    // Child may close stdin early.
                }
                finally
                {
                    try { process.StandardInput.Close(); } catch { }
                }
            }, CancellationToken.None);
        }

        var stdoutTask = DrainAsync(process.StandardOutput.BaseStream, collect: true);
        var stderrTask = DrainAsync(process.StandardError.BaseStream, collect: mergeStandardError);

        try
        {
            await process.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
            await Task.WhenAll(stdoutTask, stderrTask, writeTask).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            try { await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
            if (Volatile.Read(ref exceeded) != 0)
                throw new InspectionFailureException(InspectionFailureKind.OutputTooLarge);
            if (cancellationToken.IsCancellationRequested)
                throw;
            throw new InspectionFailureException(InspectionFailureKind.TimedOut);
        }

        if (Volatile.Read(ref exceeded) != 0)
            throw new InspectionFailureException(InspectionFailureKind.OutputTooLarge);

        lock (bufferLock)
        {
            return new ProcessOutput(buffer.ToArray(), process.ExitCode);
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Ignore races during process exit.
        }
    }
}

public static class ToolEnvironment
{
    public static Dictionary<string, string> Build(string? prependDirectory = null)
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key && entry.Value is string value)
                env[key] = value;
        }

        var pathParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(prependDirectory))
            pathParts.Add(prependDirectory);
        if (env.TryGetValue("PATH", out var existingPath) && !string.IsNullOrWhiteSpace(existingPath))
            pathParts.Add(existingPath);

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var nvmSymlink = Environment.GetEnvironmentVariable("NVM_SYMLINK");

        string[] fallbacks =
        [
            nvmSymlink ?? "",
            Path.Combine(programFiles, "nodejs"),
            Path.Combine(programFiles, "Git", "cmd"),
            Path.Combine(programFiles, "Git", "bin"),
            Path.Combine(userProfile, "scoop", "shims"),
        ];

        foreach (var dir in fallbacks)
        {
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir) &&
                !pathParts.Any(p => p.Equals(dir, StringComparison.OrdinalIgnoreCase)))
            {
                pathParts.Add(dir);
            }
        }

        env["PATH"] = string.Join(Path.PathSeparator, pathParts);
        env["GIT_TERMINAL_PROMPT"] = "0";
        env.Remove("GIT_DIR");
        env.Remove("GIT_WORK_TREE");
        env.Remove("GIT_INDEX_FILE");
        env.Remove("GIT_COMMON_DIR");
        return env;
    }

    public static string? FindExecutableOnPath(string fileName, IReadOnlyDictionary<string, string>? env = null)
    {
        var pathVar = env is not null && env.TryGetValue("PATH", out var p)
            ? p
            : Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var segment in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var candidate = Path.Combine(segment, fileName);
                if (File.Exists(candidate))
                    return candidate;
            }
            catch
            {
                // Ignore invalid PATH entries.
            }
        }
        return null;
    }

    public static string ResolveGitExecutable(IReadOnlyDictionary<string, string>? env = null) =>
        FindExecutableOnPath("git.exe", env)
        ?? FindExecutableOnPath("git", env)
        ?? "git";

    public static string ConfigDirectory(IReadOnlyDictionary<string, string>? env = null)
    {
        string? Get(string key) =>
            env is not null
                ? (env.TryGetValue(key, out var v) ? v : null)
                : Environment.GetEnvironmentVariable(key);

        var custom = Get("YUNBOX_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(custom)) return custom;

        if (OperatingSystem.IsWindows())
        {
            var appData = Get("APPDATA");
            if (!string.IsNullOrWhiteSpace(appData))
                return Path.Combine(appData, "yunbox");
        }

        var xdg = Get("XDG_CONFIG_HOME");
        if (!string.IsNullOrWhiteSpace(xdg))
            return Path.Combine(xdg, "yunbox");

        var home = Get("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".config", "yunbox");
    }

    public static string NormalizePath(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            return full.Length > 3 ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : full;
        }
        catch
        {
            return path;
        }
    }

    public static string FindRepositoryRoot(string path)
    {
        var start = NormalizePath(path);
        var current = start;
        while (!string.IsNullOrEmpty(current))
        {
            var gitMarker = Path.Combine(current, ".git");
            if (Directory.Exists(gitMarker) || File.Exists(gitMarker))
                return current;
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || parent == current) break;
            current = parent;
        }
        return start;
    }

    public static string ReadUtf8(byte[] data) => Encoding.UTF8.GetString(data);
}
