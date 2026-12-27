using System.Text;
using System.Text.Json;
using YunBox.Core.Models;

namespace YunBox.Core.Services;

public sealed class InspectionClient
{
    public string NodePath { get; }
    public string CliPath { get; }

    public InspectionClient(string nodePath, string cliPath)
    {
        NodePath = nodePath;
        CliPath = cliPath;
    }

    private Dictionary<string, string> CreateEnv() =>
        ToolEnvironment.Build(Path.GetDirectoryName(NodePath));

    public async Task<InspectionResult> InspectAsync(string repository, IReadOnlyList<string>? limits = null, CancellationToken ct = default)
    {
        var args = new List<string> { CliPath, "inspect", "--push", "--json" };
        if (limits is not null) args.AddRange(limits);
        var output = await ProcessRunner.RunAsync(NodePath, args, repository, CreateEnv(), cancellationToken: ct).ConfigureAwait(false);
        return InspectionResult.Decode(output.Data, output.ExitCode);
    }

    public async Task<DoctorReport> DoctorAsync(string repository, CancellationToken ct = default)
    {
        var output = await ProcessRunner.RunAsync(
            NodePath, [CliPath, "doctor", "--json"], repository, CreateEnv(),
            timeout: TimeSpan.FromSeconds(60), cancellationToken: ct).ConfigureAwait(false);
        return DoctorReport.Decode(output.Data, output.ExitCode);
    }

    public async Task<IReadOnlyList<CosBucket>> BucketsAsync(string directory, CancellationToken ct = default)
    {
        var output = await ProcessRunner.RunAsync(
            NodePath, [CliPath, "buckets", "--json"], directory, CreateEnv(),
            timeout: TimeSpan.FromSeconds(60), cancellationToken: ct).ConfigureAwait(false);
        return BucketListing.Decode(output.Data);
    }

    public Task<CommandOutput> SetUpCosAsync(string repository, string bucket, string region, string prefix, bool create, CancellationToken ct = default)
    {
        var args = new List<string> { CliPath, "init", "--bucket", bucket, "--region", region, "--prefix", prefix, "--yes" };
        if (create) args.Add("--create");
        return RunTextAsync(args, repository, TimeSpan.FromSeconds(120), ct: ct);
    }

    public Task<CommandOutput> SetUpS3Async(string repository, S3Setup setup, CancellationToken ct = default)
    {
        var args = new List<string> { CliPath, "init" };
        args.AddRange(setup.BuildInitArguments());
        return RunTextAsync(args, repository, TimeSpan.FromSeconds(120), ct: ct);
    }

    public Task<CommandOutput> LoginAsync(StorageProvider provider, string secretId, string secretKey, string directory, CancellationToken ct = default)
    {
        var args = new List<string> { CliPath, "login" };
        args.AddRange(provider.LoginArguments());
        args.AddRange(["--secret-id", secretId, "--secret-key-stdin"]);
        return RunTextAsync(args, directory, TimeSpan.FromSeconds(60), Encoding.UTF8.GetBytes(secretKey), ct);
    }

    public async Task<AssetTypesReport> AssetTypesAsync(string repository, CancellationToken ct = default)
    {
        var output = await ProcessRunner.RunAsync(
            NodePath, [CliPath, "types", "list", "--json"], repository, CreateEnv(),
            timeout: TimeSpan.FromSeconds(60), cancellationToken: ct).ConfigureAwait(false);
        return AssetTypesReport.Decode(output.Data, output.ExitCode);
    }

    public Task<CommandOutput> AddAssetTypesAsync(string repository, IReadOnlyList<string> ids, bool renormalize = false, CancellationToken ct = default)
    {
        var args = new List<string> { CliPath, "types", "add" };
        args.AddRange(ids);
        if (renormalize) args.Add("--renormalize");
        return RunTextAsync(args, repository, TimeSpan.FromSeconds(120), ct: ct);
    }

    public Task<CommandOutput> RemoveAssetTypesAsync(string repository, IReadOnlyList<string> ids, CancellationToken ct = default)
    {
        var args = new List<string> { CliPath, "types", "remove" };
        args.AddRange(ids);
        return RunTextAsync(args, repository, TimeSpan.FromSeconds(60), ct: ct);
    }

    public async Task<FreezeStatus> FreezeStatusAsync(string directory, CancellationToken ct = default)
    {
        var output = await ProcessRunner.RunAsync(
            NodePath, [CliPath, "freeze", "list", "--json"], directory, CreateEnv(),
            timeout: TimeSpan.FromSeconds(30), mergeStandardError: true, cancellationToken: ct).ConfigureAwait(false);
        return FreezeStatus.Decode(output.Data, output.ExitCode);
    }

    public Task<CommandOutput> SetFreezeAsync(string directory, IReadOnlyList<string> rules, string scope, string? message, string? timeZone, CancellationToken ct = default)
    {
        var args = new List<string> { CliPath, "freeze", "set" };
        args.AddRange(rules);
        var flag = FreezeStatus.ScopeFlag(scope);
        if (flag is not null) args.AddRange(flag);
        if (message is not null) args.AddRange(["--message", message]);
        if (timeZone is not null) args.AddRange(["--timezone", timeZone]);
        return RunTextAsync(args, directory, TimeSpan.FromSeconds(30), ct: ct);
    }

    public Task<CommandOutput> ClearFreezeAsync(string directory, string scope, CancellationToken ct = default)
    {
        var args = new List<string> { CliPath, "freeze", "clear" };
        var flag = FreezeStatus.ScopeFlag(scope);
        if (flag is not null) args.AddRange(flag);
        return RunTextAsync(args, directory, TimeSpan.FromSeconds(30), ct: ct);
    }

    public Task<CommandOutput> PauseFreezeAsync(string directory, string scope, FreezePauseOption option, CancellationToken ct = default)
    {
        var args = new List<string> { CliPath, "freeze", "off" };
        args.AddRange(option.Arguments);
        if (scope == "global") args.Add("--global");
        return RunTextAsync(args, directory, TimeSpan.FromSeconds(30), ct: ct);
    }

    public Task<CommandOutput> ResumeFreezeAsync(string directory, string scope, CancellationToken ct = default)
    {
        var args = new List<string> { CliPath, "freeze", "on" };
        if (scope == "global") args.Add("--global");
        return RunTextAsync(args, directory, TimeSpan.FromSeconds(30), ct: ct);
    }

    public Task<CommandOutput> InstallHookAsync(string repository, bool globally = false, bool confirm = true, bool compatible = false, bool confirmAlways = false, CancellationToken ct = default)
    {
        var args = new List<string> { CliPath, "hook", "install" };
        args.AddRange(confirm ? ["--confirm-mode", confirmAlways ? "always" : "exceeded"] : ["--no-confirm"]);
        if (globally) args.Add("--global");
        else if (compatible) args.Add("--compatible");
        return RunTextAsync(args, repository, TimeSpan.FromSeconds(30), ct: ct);
    }

    public Task<CommandOutput> RepairHookAsync(string repository, bool confirm = true, bool confirmAlways = false, CancellationToken ct = default)
    {
        var args = new List<string> { CliPath, "hook", "repair" };
        args.AddRange(confirm ? ["--confirm-mode", confirmAlways ? "always" : "exceeded"] : ["--no-confirm"]);
        return RunTextAsync(args, repository, TimeSpan.FromSeconds(30), ct: ct);
    }

    public Task<CommandOutput> UninstallHookAsync(string repository, CancellationToken ct = default) =>
        RunTextAsync([CliPath, "hook", "uninstall"], repository, TimeSpan.FromSeconds(30), ct: ct);

    public Task<CommandOutput> ClearMissingHookAsync(string repository, CancellationToken ct = default) =>
        RunTextAsync([CliPath, "hook", "clear-missing"], repository, TimeSpan.FromSeconds(30), ct: ct);

    public async Task<HookStatus> HookStatusAsync(string directory, CancellationToken ct = default)
    {
        var output = await ProcessRunner.RunAsync(
            NodePath, [CliPath, "hook", "status", "--json"], directory, CreateEnv(),
            timeout: TimeSpan.FromSeconds(30), cancellationToken: ct).ConfigureAwait(false);
        return HookStatus.Decode(output.Data, output.ExitCode);
    }

    public Task<CommandOutput> UninstallGlobalHookAsync(string directory, CancellationToken ct = default) =>
        RunTextAsync([CliPath, "hook", "uninstall", "--global"], directory, TimeSpan.FromSeconds(30), ct: ct);

    public async Task<PushHistoryReport> PushHistoryAsync(CancellationToken ct = default)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var output = await ProcessRunner.RunAsync(
            NodePath, [CliPath, "history", "--all", "--json"], home, CreateEnv(),
            timeout: TimeSpan.FromSeconds(15), cancellationToken: ct).ConfigureAwait(false);
        return PushHistoryReport.Decode(output.Data, output.ExitCode);
    }

    public async Task<PushHistoryReport> ClearPushHistoryAsync(string? project, CancellationToken ct = default)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var args = new List<string> { CliPath, "history", "clear", "--yes", "--json" };
        if (project is not null) args.AddRange(["--project", project]);
        else args.Add("--all");
        var output = await ProcessRunner.RunAsync(
            NodePath, args, home, CreateEnv(),
            timeout: TimeSpan.FromSeconds(15), cancellationToken: ct).ConfigureAwait(false);
        _ = PushHistoryReport.Decode(output.Data, output.ExitCode);
        return await PushHistoryAsync(ct).ConfigureAwait(false);
    }

    public ContentReader CreateContentReader(string repository) => new(repository, CreateEnv());

    private async Task<CommandOutput> RunTextAsync(IReadOnlyList<string> args, string directory, TimeSpan timeout, byte[]? input = null, CancellationToken ct = default)
    {
        var output = await ProcessRunner.RunAsync(
            NodePath, args, directory, CreateEnv(), timeout,
            outputLimit: 1024 * 1024, input: input, mergeStandardError: true, cancellationToken: ct).ConfigureAwait(false);
        return new CommandOutput(output.ExitCode, Encoding.UTF8.GetString(output.Data));
    }

    private sealed record RuntimeConfig(string? Node);

    public static InspectionClient ResolveBundled(string? nodeOverride = null, string? baseDirectory = null)
    {
        var baseDir = baseDirectory ?? AppContext.BaseDirectory;
        var cliPath = FindCliPath(baseDir)
            ?? throw new InspectionFailureException(InspectionFailureKind.MissingCli);

        var env = ToolEnvironment.Build();
        string? configuredNode = null;
        var runtimeJson = Path.Combine(baseDir, "runtime.json");
        if (File.Exists(runtimeJson))
        {
            try
            {
                var config = JsonSerializer.Deserialize<RuntimeConfig>(File.ReadAllText(runtimeJson), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                configuredNode = config?.Node;
            }
            catch { }
        }

        string? nodePath;
        if (!string.IsNullOrWhiteSpace(nodeOverride))
        {
            var expanded = Environment.ExpandEnvironmentVariables(nodeOverride.Trim());
            nodePath = File.Exists(expanded) ? expanded : null;
        }
        else
        {
            var candidates = new List<string?> { configuredNode };
            candidates.Add(ToolEnvironment.FindExecutableOnPath("node.exe", env));
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var nvmSymlink = Environment.GetEnvironmentVariable("NVM_SYMLINK");
            if (!string.IsNullOrWhiteSpace(nvmSymlink))
                candidates.Add(Path.Combine(nvmSymlink, "node.exe"));
            candidates.Add(Path.Combine(programFiles, "nodejs", "node.exe"));
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "scoop", "shims", "node.exe"));
            nodePath = candidates.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c) && File.Exists(c));
        }

        if (string.IsNullOrWhiteSpace(nodePath))
            throw new InspectionFailureException(InspectionFailureKind.MissingNode);

        return new InspectionClient(nodePath, cliPath);
    }

    public static string? FindCliPath(string baseDir)
    {
        var direct = Path.Combine(baseDir, "cli", "cli.mjs");
        if (File.Exists(direct)) return direct;

        var current = baseDir;
        for (var i = 0; i < 12 && !string.IsNullOrEmpty(current); i++)
        {
            var devCandidate = Path.Combine(current, "packages", "cli", "dist", "cli.mjs");
            if (File.Exists(devCandidate)) return devCandidate;
            var parent = Path.GetDirectoryName(current);
            if (parent == current) break;
            current = parent;
        }
        return null;
    }
}
