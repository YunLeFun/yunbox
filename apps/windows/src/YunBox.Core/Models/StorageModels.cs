using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace YunBox.Core.Models;

public enum StorageProvider
{
    Cos,
    S3,
}

public static class StorageProviderExtensions
{
    public static string Id(this StorageProvider p) => p == StorageProvider.S3 ? "s3" : "cos";
    public static string StepLabel(this StorageProvider p) => p == StorageProvider.S3 ? "S3" : "COS";
    public static IReadOnlyList<string> LoginArguments(this StorageProvider p) =>
        p == StorageProvider.Cos ? [] : ["--provider", "s3"];
}

public enum S3ServiceKind
{
    R2,
    Aws,
    Minio,
    Custom,
}

public static class S3ServiceKindExtensions
{
    public static S3ServiceKind FromEndpoint(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint) || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri))
            return S3ServiceKind.Custom;
        var host = uri.Host.ToLowerInvariant();
        if (host.EndsWith(".r2.cloudflarestorage.com", StringComparison.Ordinal)) return S3ServiceKind.R2;
        if (host == "amazonaws.com" || host.EndsWith(".amazonaws.com", StringComparison.Ordinal)) return S3ServiceKind.Aws;
        if (host.Contains("minio", StringComparison.Ordinal)) return S3ServiceKind.Minio;
        return S3ServiceKind.Custom;
    }

    public static string DisplayName(this S3ServiceKind kind) => kind switch
    {
        S3ServiceKind.R2 => "Cloudflare R2",
        S3ServiceKind.Aws => "AWS S3",
        S3ServiceKind.Minio => "MinIO",
        _ => Strings.Get("S3 兼容存储", "S3-compatible storage"),
    };

    public static string ShortName(this S3ServiceKind kind) => kind switch
    {
        S3ServiceKind.R2 => "R2",
        S3ServiceKind.Aws => "AWS S3",
        S3ServiceKind.Minio => "MinIO",
        _ => "S3",
    };
}

/// <summary><c>yunbox doctor --json</c> report.</summary>
public sealed record DoctorReport(
    [property: JsonPropertyName("schemaVersion")] int SchemaVersion,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("mode")] string Mode,
    [property: JsonPropertyName("provider")] string? ProviderId,
    [property: JsonPropertyName("location")] StorageLocation? Location,
    [property: JsonPropertyName("steps")] IReadOnlyList<DoctorStep> Steps)
{
    [JsonIgnore] public bool IsHealthy => Status == "ok";
    [JsonIgnore] public IReadOnlyList<DoctorStep> Failures => Steps.Where(s => s.Status == "fail").ToList();

    [JsonIgnore]
    public StorageProvider? Provider => Mode != "cos" ? null : (ProviderId ?? "cos") switch
    {
        "cos" => StorageProvider.Cos,
        "s3" => StorageProvider.S3,
        _ => null,
    };

    [JsonIgnore]
    public S3ServiceKind? S3Service =>
        Provider == StorageProvider.S3 ? S3ServiceKindExtensions.FromEndpoint(Location?.Endpoint) : null;

    [JsonIgnore]
    public string StorageName
    {
        get
        {
            if (S3Service is { } s3) return s3.ShortName();
            if (Mode == "cos" && Provider is null && ProviderId is not null) return ProviderId.ToUpperInvariant();
            return "COS";
        }
    }

    [JsonIgnore]
    public string StorageFullName
    {
        get
        {
            if (S3Service is { } s3) return s3.DisplayName();
            return Provider == StorageProvider.Cos || Mode != "cos"
                ? Strings.Get("腾讯云 COS", "Tencent Cloud COS")
                : StorageName;
        }
    }

    [JsonIgnore]
    public bool NeedsLogin
    {
        get
        {
            var p = Provider ?? (Mode == "none" ? StorageProvider.Cos : (StorageProvider?)null);
            if (p is null) return false;
            var expected = $"{p.Value.StepLabel()} 密钥";
            return Failures.Any(s => s.Title == expected);
        }
    }

    public static DoctorReport Decode(byte[] data, int exitCode)
    {
        if (exitCode is not (0 or 1))
            throw new InspectionFailureException(InspectionFailureKind.InvalidReport);
        var report = JsonSerializer.Deserialize<DoctorReport>(data, JsonDefaults.Options);
        if (report is null || report.SchemaVersion != 1)
            throw new InspectionFailureException(InspectionFailureKind.InvalidReport);
        return report;
    }
}

public sealed record StorageLocation(
    [property: JsonPropertyName("bucket")] string Bucket,
    [property: JsonPropertyName("region")] string Region,
    [property: JsonPropertyName("prefix")] string Prefix,
    [property: JsonPropertyName("endpoint")] string? Endpoint)
{
    [JsonIgnore]
    public string Label
    {
        get
        {
            var place = Region;
            if (!string.IsNullOrWhiteSpace(Endpoint) && Uri.TryCreate(Endpoint, UriKind.Absolute, out var uri))
                place = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
            var suffix = string.IsNullOrEmpty(Prefix) ? "" : $"{Prefix}/";
            return $"{Bucket}（{place}）/{suffix}";
        }
    }
}

public sealed record DoctorStep(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("detail")] string? Detail,
    [property: JsonPropertyName("fixes")] IReadOnlyList<string>? Fixes);

public sealed class S3Setup
{
    private static readonly Regex R2AccountRegex = new("^[0-9a-fA-F]{32}$", RegexOptions.Compiled);

    public S3ServiceKind Service { get; set; } = S3ServiceKind.R2;
    public string AccountId { get; set; } = "";
    public string Endpoint { get; set; } = "";
    public string Region { get; set; } = "";
    public string Bucket { get; set; } = "";
    public string Prefix { get; set; } = "";

    public string? Validate()
    {
        if (Service == S3ServiceKind.R2 && !R2AccountRegex.IsMatch(AccountId.Trim()))
            return Strings.Get(
                "R2 账户 ID 是 32 位十六进制字符，在 Cloudflare 控制台的 R2 概览页可以复制。",
                "R2 Account ID is a 32-character hex string found on the R2 overview page in Cloudflare.");

        if (Service is S3ServiceKind.Minio or S3ServiceKind.Custom)
        {
            if (!Uri.TryCreate(Endpoint.Trim(), UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
                return Strings.Get(
                    "填写服务地址（不含 bucket），例如 https://minio.example.com。",
                    "Enter the service endpoint without the bucket, e.g. https://minio.example.com.");
            var scheme = uri.Scheme.ToLowerInvariant();
            var host = uri.Host.ToLowerInvariant();
            var isLocal = host is "localhost" or "127.0.0.1" or "::1" or "[::1]";
            if (scheme != "https" && !(scheme == "http" && isLocal))
                return Strings.Get(
                    "服务地址必须是 https，只有本机地址可以用 http。",
                    "Endpoint must use https; http is allowed only for localhost.");
        }

        if (string.IsNullOrWhiteSpace(Bucket))
            return Strings.Get(
                "填写已在服务控制台建好的 bucket 名称。",
                "Enter the name of an existing private bucket created in the provider console.");

        return null;
    }

    public IReadOnlyList<string> BuildInitArguments()
    {
        var args = new List<string> { "--provider", "s3" };
        switch (Service)
        {
            case S3ServiceKind.R2:
                args.AddRange(["--preset", "r2", "--account-id", AccountId.Trim().ToLowerInvariant()]);
                break;
            case S3ServiceKind.Aws:
                args.AddRange(["--preset", "aws"]);
                break;
            case S3ServiceKind.Minio:
                args.AddRange(["--preset", "minio", "--endpoint", Endpoint.Trim()]);
                break;
            default:
                args.AddRange(["--endpoint", Endpoint.Trim()]);
                break;
        }
        if (Service != S3ServiceKind.R2 && !string.IsNullOrWhiteSpace(Region))
            args.AddRange(["--region", Region.Trim()]);
        args.AddRange(["--bucket", Bucket.Trim(), "--prefix", Prefix.Trim(), "--yes"]);
        return args;
    }
}

public sealed record CosBucket(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("region")] string Region)
{
    public override string ToString() => $"{Name}（{Region}）";
}

public sealed record BucketListing(
    [property: JsonPropertyName("schemaVersion")] int SchemaVersion,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("buckets")] IReadOnlyList<CosBucket>? Buckets,
    [property: JsonPropertyName("error")] BucketListingFailure? Error)
{
    public static IReadOnlyList<CosBucket> Decode(byte[] data)
    {
        var listing = JsonSerializer.Deserialize<BucketListing>(data, JsonDefaults.Options);
        if (listing is null || listing.SchemaVersion != 1)
            throw new InspectionFailureException(InspectionFailureKind.InvalidReport);
        if (listing.Error is not null)
            throw new BucketListingException(listing.Error.Code, listing.Error.Message);
        return listing.Buckets ?? [];
    }
}

public sealed record BucketListingFailure(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("message")] string Message);

public sealed class BucketListingException : Exception
{
    public string Code { get; }
    public bool NeedsLogin => Code is "NO_CREDENTIALS" or "INVALID_CREDENTIALS";

    public BucketListingException(string code, string message) : base(message)
    {
        Code = code;
    }
}

public enum CommandOutputMark
{
    None,
    Pass,
    Warn,
    Fail,
    Skip,
    Error,
}

public sealed record CommandOutputLine(CommandOutputMark Mark, string Marker, string Body);

public sealed record CommandOutput(int ExitCode, string Text)
{
    public bool Succeeded => ExitCode == 0;

    public IReadOnlyList<CommandOutputLine> ParseLines()
    {
        var trimmed = Text.Trim('\r', '\n');
        if (trimmed.Length == 0) return [];
        (string Marker, CommandOutputMark Mark)[] prefixes =
        [
            ("✓ ", CommandOutputMark.Pass),
            ("! ", CommandOutputMark.Warn),
            ("✗ ", CommandOutputMark.Fail),
            ("- ", CommandOutputMark.Skip),
            ("错误：", CommandOutputMark.Error),
        ];

        return trimmed.Replace("\r\n", "\n").Split('\n').Select(line =>
        {
            foreach (var (marker, mark) in prefixes)
            {
                if (line.StartsWith(marker, StringComparison.Ordinal))
                    return new CommandOutputLine(mark, marker, line[marker.Length..]);
            }
            return new CommandOutputLine(CommandOutputMark.None, "", line);
        }).ToList();
    }
}
