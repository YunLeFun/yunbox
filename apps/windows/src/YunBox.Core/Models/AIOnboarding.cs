using System.Text.RegularExpressions;

namespace YunBox.Core.Models;

/// <summary>Generates a copyable prompt for AI coding assistants without ever touching secrets.</summary>
public static class AIOnboarding
{
    private static readonly Regex SafeArgRegex = new(@"^[\w%+,./:=@\\-]+$", RegexOptions.Compiled);

    public static string BuildPrompt(
        string repositoryPath,
        DoctorReport? report,
        StorageProvider provider = StorageProvider.Cos,
        string? nodePath = null,
        string? cliPath = null)
    {
        var hasBundled = !string.IsNullOrWhiteSpace(nodePath) && !string.IsNullOrWhiteSpace(cliPath);
        var commandNote = hasBundled
            ? Strings.Get(
                $"下面命令里的 YB 请替换为云匣客户端自带的 CLI：{QuoteArg(nodePath!)} {QuoteArg(cliPath!)}；终端里已经有 yunbox 命令时，也可以直接用 yunbox / git yunbox。",
                $"Replace YB below with the CLI bundled in YunBox: {QuoteArg(nodePath!)} {QuoteArg(cliPath!)}. If yunbox is already installed globally, use yunbox / git yunbox directly.")
            : Strings.Get(
                "如果终端里没有 yunbox 命令，可以先 npm install -g yunbox（需要 Node.js 22.18+）。",
                "If yunbox is not installed, run npm install -g yunbox first (requires Node.js 22.18+).");

        var yb = hasBundled ? "YB" : "yunbox";
        var gitYb = hasBundled ? "YB" : "git yunbox";
        var currentStatus = DescribeStatus(report);
        var target = report?.Mode == "cos" ? (report.Provider ?? StorageProvider.S3) : provider;

        if (target == StorageProvider.S3)
        {
            return Strings.Get(
                $"""
                请帮我把这个 Git 仓库接入云匣 YunBox（Git LFS 素材直传我自己的 S3 兼容存储，例如 Cloudflare R2、AWS S3、MinIO，不需要服务端），并安装推送检查。

                仓库：{repositoryPath}
                当前状态：{currentStatus}
                {commandNote}

                按顺序做，每一步先读 JSON 结果再决定下一步：
                1. 在仓库目录运行 `{yb} doctor --json` 查看现状；不清楚的选项看 `{gitYb} init --help`。
                2. 如果报告缺少 S3 密钥（标题为「S3 密钥」的失败项），或者第 4 步提示本机还没有 S3 密钥：停下来，请我自己在终端运行 `{yb} login --provider s3`，或在云匣客户端的「存储」面板里保存。不要向我索要 Access Key ID / Secret Access Key，也不要把密钥写进命令行参数、文件或仓库。
                3. 云匣不能列出或新建 S3 的 bucket。和我确认用哪个服务（Cloudflare R2、AWS S3、MinIO 或其他 endpoint）、我已在服务控制台建好的私有 bucket，以及目录前缀（默认 yunbox/<owner>/<repo>）；R2 还需要账户 ID。
                4. 运行 `{gitYb} init --preset r2 --account-id <账户 ID> --bucket <名称> --prefix <前缀> --yes`；AWS S3 用 `--preset aws --region <地域>`，MinIO 用 `--preset minio --endpoint <地址>`，其他服务用 `--provider s3 --endpoint <地址> --region <地域>`。
                5. 再运行 `{yb} doctor --json`，确认没有失败项；有失败项时按其中的 fixes 处理或告诉我。
                6. 运行 `{yb} hook install`，让 pre-push 在上传前检查体积和禁推时段。
                7. 问我是否需要禁推时段；需要时用 `{yb} freeze set "Mo-Fr 09:00-18:00"`（团队共享加 --shared），再用 `{yb} freeze check --json` 核对。
                8. 把 .gitattributes、.yunbox/config 的改动给我看，由我决定是否提交；不要 git push，也不要改动已有提交。
                """,
                $"""
                Please connect this Git repository to YunBox (direct Git LFS uploads to my own S3-compatible storage such as Cloudflare R2, AWS S3, or MinIO) and install push checks.

                Repository: {repositoryPath}
                Current status: {currentStatus}
                {commandNote}

                Follow these steps in order, reading JSON output after each step:
                1. Run `{yb} doctor --json` in the repository; inspect `{gitYb} init --help` if needed.
                2. If S3 credentials are missing, stop and ask me to run `{yb} login --provider s3` or save them in YunBox's Storage panel. Never ask me for secrets or commit them.
                3. Confirm the provider (R2 / AWS S3 / MinIO / custom endpoint), existing private bucket, and prefix (default yunbox/<owner>/<repo>). For R2, also ask for the Account ID.
                4. Run `{gitYb} init --preset r2 --account-id <ID> --bucket <name> --prefix <prefix> --yes` (or `--preset aws` / `--preset minio` / `--provider s3 --endpoint`).
                5. Re-run `{yb} doctor --json` and verify all checks pass.
                6. Run `{yb} hook install` to enable pre-push checks and freeze enforcement.
                7. Ask if I want a freeze window (e.g. `{yb} freeze set "Mo-Fr 09:00-18:00"`).
                8. Show me changes to .gitattributes and .yunbox/config without committing or pushing.
                """);
        }

        return Strings.Get(
            $"""
            请帮我把这个 Git 仓库接入云匣 YunBox（Git LFS 素材直传我自己的腾讯云 COS，不需要服务端），并安装推送检查。

            仓库：{repositoryPath}
            当前状态：{currentStatus}
            {commandNote}

            按顺序做，每一步先读 JSON 结果再决定下一步：
            1. 在仓库目录运行 `{yb} doctor --json` 查看现状；不清楚的选项看 `{gitYb} init --help`。
            2. 如果报告缺少 COS 密钥（标题为「COS 密钥」的失败项）：停下来，请我自己在终端运行 `{yb} login`，或在云匣客户端的「存储」面板里保存。不要向我索要 SecretId / SecretKey，也不要把密钥写进命令行参数、文件或仓库。
            3. 运行 `{yb} buckets --json` 列出可用的 bucket，和我确认用哪个 bucket 和目录前缀（默认 yunbox/<owner>/<repo>）；需要新建 bucket 时先问我。
            4. 运行 `{gitYb} init --bucket <名称-APPID> --region <地域> --prefix <前缀> --yes`（新建 bucket 再加 --create）。
            5. 再运行 `{yb} doctor --json`，确认没有失败项；有失败项时按其中的 fixes 处理或告诉我。
            6. 运行 `{yb} hook install`，让 pre-push 在上传前检查体积和禁推时段。
            7. 问我是否需要禁推时段；需要时用 `{yb} freeze set "Mo-Fr 09:00-18:00"`（团队共享加 --shared），再用 `{yb} freeze check --json` 核对。
            8. 把 .gitattributes、.yunbox/config 的改动给我看，由我决定是否提交；不要 git push，也不要改动已有提交。
            """,
            $"""
            Please connect this Git repository to YunBox (direct Git LFS uploads to my own Tencent Cloud COS) and install push checks.

            Repository: {repositoryPath}
            Current status: {currentStatus}
            {commandNote}

            Follow these steps in order, reading JSON output after each step:
            1. Run `{yb} doctor --json` in the repository; inspect `{gitYb} init --help` if needed.
            2. If COS credentials are missing, stop and ask me to run `{yb} login` or save them in YunBox's Storage panel. Never ask me for secrets.
            3. Run `{yb} buckets --json` and confirm the bucket and prefix (default yunbox/<owner>/<repo>) with me.
            4. Run `{gitYb} init --bucket <name-APPID> --region <region> --prefix <prefix> --yes` (add --create only if I confirm).
            5. Re-run `{yb} doctor --json` and verify all checks pass.
            6. Run `{yb} hook install` to enable pre-push checks and freeze enforcement.
            7. Ask if I want a freeze window (e.g. `{yb} freeze set "Mo-Fr 09:00-18:00"`).
            8. Show me changes to .gitattributes and .yunbox/config without committing or pushing.
            """);
    }

    public static string DescribeStatus(DoctorReport? report)
    {
        if (report is null)
            return Strings.Get("还没有检查，请先运行 doctor", "Not checked yet; run doctor first");
        var failures = report.Failures.Select(f => f.Title).ToList();
        return report.Mode switch
        {
            "cos" when report.IsHealthy => Strings.Get(
                $"已直连 {report.StorageFullName}（{report.Location?.Label ?? ""}），检查全部通过；只需确认推送检查和禁推时段",
                $"Connected to {report.StorageFullName} ({report.Location?.Label ?? ""}), all checks passed"),
            "cos" => Strings.Get(
                $"已直连 {report.StorageFullName}（{report.Location?.Label ?? ""}），需要处理：{string.Join("、", failures)}",
                $"Connected to {report.StorageFullName} ({report.Location?.Label ?? ""}), needs attention: {string.Join(", ", failures)}"),
            "server" => Strings.Get(
                "使用 YunBox 服务端（lfs.url）；改成直连存储需要 git yunbox init --force，先和我确认",
                "Uses YunBox server (lfs.url); switching to direct storage requires git yunbox init --force"),
            _ => FormatNotConnected(failures),
        };
    }

    private static string FormatNotConnected(List<string> failures)
    {
        var others = failures.Where(t => t != "YunBox").ToList();
        return others.Count == 0
            ? Strings.Get("未接入", "Not connected")
            : Strings.Get($"未接入；另外需要处理：{string.Join("、", others)}", $"Not connected; also check: {string.Join(", ", others)}");
    }

    public static string QuoteArg(string value) =>
        SafeArgRegex.IsMatch(value) ? value : $"\"{value.Replace("\"", "\\\"")}\"";
}
