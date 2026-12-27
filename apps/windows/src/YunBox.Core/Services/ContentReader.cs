using System.Text;
using System.Text.RegularExpressions;

namespace YunBox.Core.Services;

public enum PreviewKind
{
    Image,
    Text,
    Other,
}

public sealed class ContentFailureException : Exception
{
    public ContentFailureException(string message) : base(message) { }
}

/// <summary>
/// Reads pushed versions strictly by OID from the local LFS store or <c>git cat-file blob</c>.
/// Never reads the worktree, which can differ from pushed commits.
/// </summary>
public sealed class ContentReader
{
    private static readonly Regex OidRegex = new("^(?:[0-9a-f]{40}|[0-9a-f]{64})$", RegexOptions.Compiled);
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".ico", ".tif", ".tiff", ".avif",
    };

    private static readonly HashSet<char> InvalidFileChars = Path.GetInvalidFileNameChars().ToHashSet();

    public string Repository { get; }
    private readonly Dictionary<string, string> _environment;
    private readonly string _gitExecutable;

    public ContentReader(string repository, IReadOnlyDictionary<string, string>? environment = null)
    {
        Repository = repository;
        _environment = environment is null
            ? ToolEnvironment.Build()
            : new Dictionary<string, string>(environment, StringComparer.OrdinalIgnoreCase);
        _environment["GIT_NO_LAZY_FETCH"] = "1";
        _environment["GIT_OPTIONAL_LOCKS"] = "0";
        _gitExecutable = ToolEnvironment.ResolveGitExecutable(_environment);
    }

    public async Task ExportAsync(string oid, string destinationFile, string? lfsObjectsDirOverride = null, CancellationToken ct = default)
    {
        if (!OidRegex.IsMatch(oid))
            throw new ContentFailureException(Strings.Get("对象 ID 无效。", "Invalid object ID."));

        if (File.Exists(destinationFile)) return;
        var parentDir = Path.GetDirectoryName(destinationFile)!;
        Directory.CreateDirectory(parentDir);

        var partial = Path.Combine(parentDir, $".partial-{Guid.NewGuid():N}");
        try
        {
            var copiedFromLfs = false;
            if (oid.Length == 64)
            {
                var lfsDir = lfsObjectsDirOverride ?? await TryGetLfsObjectsDirAsync(ct).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(lfsDir))
                {
                    var stored = Path.Combine(lfsDir, oid[..2], oid[2..4], oid);
                    if (File.Exists(stored))
                    {
                        await using var src = new FileStream(stored, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
                        await using var dst = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                        await src.CopyToAsync(dst, 81920, ct).ConfigureAwait(false);
                        copiedFromLfs = true;
                    }
                }
            }

            if (!copiedFromLfs)
            {
                var output = await RunGitAsync(["cat-file", "blob", oid], 512 * 1024 * 1024, ct).ConfigureAwait(false);
                if (output.ExitCode != 0)
                    throw new ContentFailureException(Strings.Get(
                        "这个版本不在本地：LFS 旧版本可能尚未下载，或仓库是部分克隆。",
                        "This version is not available locally (old LFS payload not downloaded or partial clone)."));
                await File.WriteAllBytesAsync(partial, output.Data, ct).ConfigureAwait(false);
            }

            try
            {
                File.Move(partial, destinationFile, overwrite: false);
            }
            catch (IOException) when (File.Exists(destinationFile))
            {
                // Another export finished first.
            }
        }
        finally
        {
            if (File.Exists(partial))
            {
                try { File.Delete(partial); } catch { }
            }
        }
    }

    /// <summary>Returns unified diff starting from the first hunk, or <c>null</c> for binary files.</summary>
    public async Task<string?> DiffAsync(string? beforeFile, string? afterFile, CancellationToken ct = default)
    {
        string? emptyTemp = null;
        try
        {
            if (beforeFile is null || afterFile is null)
            {
                emptyTemp = Path.Combine(Path.GetTempPath(), $"yunbox-empty-{Guid.NewGuid():N}");
                await File.WriteAllBytesAsync(emptyTemp, [], ct).ConfigureAwait(false);
            }

            var left = beforeFile ?? emptyTemp!;
            var right = afterFile ?? emptyTemp!;
            var output = await RunGitAsync(
                ["diff", "--no-index", "--no-color", "--no-ext-diff", "--no-textconv", "--", left, right],
                16 * 1024 * 1024, ct).ConfigureAwait(false);

            if (output.ExitCode is not (0 or 1))
                throw new ContentFailureException(Strings.Get("无法生成差异。", "Failed to generate diff."));

            var text = Encoding.UTF8.GetString(output.Data);
            if (text.Contains("\nBinary files ", StringComparison.Ordinal) || text.StartsWith("Binary files ", StringComparison.Ordinal))
                return null;

            var hunkIndex = text.IndexOf("\n@@", StringComparison.Ordinal);
            return hunkIndex < 0 ? "" : text[(hunkIndex + 1)..];
        }
        finally
        {
            if (emptyTemp is not null && File.Exists(emptyTemp))
            {
                try { File.Delete(emptyTemp); } catch { }
            }
        }
    }

    public async Task<string?> TryGetLfsObjectsDirAsync(CancellationToken ct = default)
    {
        try
        {
            var output = await RunGitAsync(["rev-parse", "--git-common-dir"], 64 * 1024, ct).ConfigureAwait(false);
            if (output.ExitCode != 0) return null;
            var raw = Encoding.UTF8.GetString(output.Data).Trim();
            if (string.IsNullOrEmpty(raw)) return null;
            var common = Path.IsPathFullyQualified(raw) ? raw : Path.Combine(Repository, raw);
            return Path.GetFullPath(Path.Combine(common, "lfs", "objects"));
        }
        catch
        {
            return null;
        }
    }

    private Task<ProcessOutput> RunGitAsync(IReadOnlyList<string> args, int outputLimit, CancellationToken ct) =>
        ProcessRunner.RunAsync(_gitExecutable, args, Repository, _environment, TimeSpan.FromSeconds(60), outputLimit, cancellationToken: ct);

    public static PreviewKind DetectKind(string filePath, string repoRelativePath)
    {
        var ext = Path.GetExtension(repoRelativePath);
        if (!string.IsNullOrEmpty(ext) && ImageExtensions.Contains(ext))
            return PreviewKind.Image;

        try
        {
            using var stream = File.OpenRead(filePath);
            var buffer = new byte[Math.Min(8000, (int)Math.Min(stream.Length, 8000))];
            var read = stream.Read(buffer, 0, buffer.Length);
            for (var i = 0; i < read; i++)
            {
                if (buffer[i] == 0) return PreviewKind.Other;
            }
            return PreviewKind.Text;
        }
        catch
        {
            return PreviewKind.Other;
        }
    }

    public static string SanitizeFileName(string repoPath, string? tag = null)
    {
        var slash = Math.Max(repoPath.LastIndexOf('/'), repoPath.LastIndexOf('\\'));
        var rawName = slash >= 0 ? repoPath[(slash + 1)..] : repoPath;
        var cleaned = new string(rawName.Select(c => char.IsControl(c) || InvalidFileChars.Contains(c) ? '_' : c).ToArray());
        var dot = cleaned.LastIndexOf('.');
        var hasExtension = dot > 0 && cleaned.Length - dot is >= 2 and <= 17 && !cleaned[(dot + 1)..].Any(char.IsWhiteSpace);
        var ext = hasExtension ? cleaned[dot..] : "";
        var stem = hasExtension ? cleaned[..dot] : cleaned;
        while (Encoding.UTF8.GetByteCount(stem) > 150 && stem.Length > 1)
            stem = stem[..^1];
        var result = $"{stem}{(tag is null ? "" : $"（{tag}）")}{ext}".TrimEnd('.', ' ');
        return result is "" or "." or ".." ? $"file{result}" : result;
    }
}
