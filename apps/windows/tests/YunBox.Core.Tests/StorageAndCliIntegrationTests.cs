using System.Text;
using Xunit;
using YunBox.Core.Models;
using YunBox.Core.Services;

namespace YunBox.Core.Tests;

public class StorageAndCliIntegrationTests
{
    [Fact]
    public void RecentRepositories_PinsAndLimits()
    {
        var recents = new RecentRepositories(limit: 2);
        recents.Open(@"C:\r1");
        recents.Open(@"C:\r2");
        var dropped = recents.Open(@"C:\r3");
        Assert.Equal([@"C:\r1"], dropped);
        Assert.Equal([@"C:\r3", @"C:\r2"], recents.Paths);

        recents.Pin(@"C:\r2");
        Assert.True(recents.IsPinned(@"C:\r2"));
        Assert.Equal([@"C:\r2", @"C:\r3"], recents.All);
        Assert.True(recents.Unpin(@"C:\r2").Count == 0);
    }

    [Fact]
    public void InspectionCache_RoundTripsAndPrunes()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"yunbox-cache-test-{Guid.NewGuid():N}");
        try
        {
            var cache = new InspectionCache(dir);
            var json = """
            {
              "schemaVersion": 1, "status": "ok",
              "limits": { "gitBytes": 100, "lfsBytes": 100, "fileBytes": 100 },
              "warnings": [], "changes": [],
              "git": { "packBytes": 10, "packComplete": true, "packCapBytes": 10, "exceedsLimit": false, "blobBytes": 10, "blobCount": 0, "pointerBytes": 0, "files": [] },
              "lfs": { "candidateBytes": 0, "candidateCount": 0, "remoteChecked": false, "remoteStorage": null, "uploadBytes": null, "exceedsLimit": false, "files": [] }
            }
            """;
            var res = InspectionResult.Decode(Encoding.UTF8.GetBytes(json), 0);
            cache.Store(res, @"C:\repoA", DateTimeOffset.UtcNow);
            cache.Store(res, @"C:\repoB", DateTimeOffset.UtcNow);
            Assert.NotNull(cache.Load(@"C:\repoA"));
            cache.Prune([@"C:\repoA"]);
            Assert.NotNull(cache.Load(@"C:\repoA"));
            Assert.Null(cache.Load(@"C:\repoB"));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void BlockedPushes_AcceptsWindowsPathsAndRespectsDismissals()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"yunbox-bp-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var now = DateTimeOffset.UtcNow;
            var recent = now.AddMinutes(-5).ToString("O");
            var legacy = Path.Combine(dir, BlockedPushes.LegacyFileName);
            var repoDir = dir.Replace("\\", "\\\\");
            File.WriteAllText(legacy, $$"""{"version":1,"entries":[{"root":"{{repoDir}}","at":"{{recent}}","reason":"exceeded","summary":"too big"}]}""");
            var loaded = BlockedPushes.Load(legacy);
            Assert.Single(loaded);
            Assert.Single(BlockedPushes.Recent(loaded, now));
            var dismissed = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase) { [dir] = now };
            Assert.Empty(BlockedPushes.Recent(loaded, now, dismissed));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ContentReader_SanitizesWindowsFileNames()
    {
        Assert.Equal("hero（推送后）.png", ContentReader.SanitizeFileName("assets/hero.png", "推送后"));
        Assert.Equal("a_b_c.txt", ContentReader.SanitizeFileName("dir/a:b*c.txt"));
    }

    [Fact]
    public async Task ProcessRunner_RejectsMissingWorkingDirectory()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"yunbox-does-not-exist-{Guid.NewGuid():N}");
        await Assert.ThrowsAsync<InspectionFailureException>(() =>
            ProcessRunner.RunAsync("git", ["status"], missing));
    }

    [Fact]
    public void AIOnboarding_GeneratesPromptWithoutSecrets()
    {
        var prompt = AIOnboarding.BuildPrompt(@"C:\repo", null, StorageProvider.S3, "node.exe", "cli.mjs");
        Assert.Contains("login --provider s3", prompt);
        Assert.Contains(@"C:\repo", prompt);
    }

    [Fact]
    public async Task RealCli_InspectsTempGitRepository()
    {
        var cli = InspectionClient.FindCliPath(AppContext.BaseDirectory);
        Assert.NotNull(cli);
        var env = ToolEnvironment.Build();
        var node = ToolEnvironment.FindExecutableOnPath("node.exe", env);
        Assert.NotNull(node);

        var repo = Path.Combine(Path.GetTempPath(), $"yunbox-win-cli-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(repo);
        try
        {
            var git = ToolEnvironment.ResolveGitExecutable(env);
            await ProcessRunner.RunAsync(git, ["init", "-b", "main"], repo, env);
            await ProcessRunner.RunAsync(git, ["config", "user.email", "test@yunle.fun"], repo, env);
            await ProcessRunner.RunAsync(git, ["config", "user.name", "Test"], repo, env);
            var big = new byte[2048];
            new Random(42).NextBytes(big);
            await File.WriteAllBytesAsync(Path.Combine(repo, "blob.bin"), big);
            await ProcessRunner.RunAsync(git, ["add", "blob.bin"], repo, env);
            await ProcessRunner.RunAsync(git, ["commit", "-m", "add blob"], repo, env);

            var client = new InspectionClient(node, cli);
            var exceeded = await client.InspectAsync(repo, ["--git-limit", "512", "--file-limit", "1024"]);
            Assert.Equal("exceeded", exceeded.Report.Status);
            Assert.True(exceeded.Report.Git.ExceedsLimit);
            Assert.Single(exceeded.Report.Files);

            var types = await client.AssetTypesAsync(repo);
            Assert.NotEmpty(types.Categories);

            var hooks = await client.HookStatusAsync(repo);
            Assert.True(hooks.Repository);
            Assert.True(hooks.Git.Found);

            var reader = client.CreateContentReader(repo);
            var exported = Path.Combine(repo, ".exported.bin");
            await reader.ExportAsync(exceeded.Report.Files[0].Object.Oid, exported);
            Assert.Equal(2048, new FileInfo(exported).Length);
        }
        finally
        {
            if (Directory.Exists(repo))
            {
                foreach (var file in Directory.EnumerateFiles(repo, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
                }
                try { Directory.Delete(repo, recursive: true); } catch { }
            }
        }
    }
}
