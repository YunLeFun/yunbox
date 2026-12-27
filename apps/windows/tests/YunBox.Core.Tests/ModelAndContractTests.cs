using System.Text;
using Xunit;
using YunBox.Core.Models;
using YunBox.Core.Services;

namespace YunBox.Core.Tests;

public class ModelAndContractTests
{
    private static readonly string SampleInspectionJson = """
    {
      "schemaVersion": 1,
      "status": "exceeded",
      "limits": { "gitBytes": 921600, "lfsBytes": 104857600, "fileBytes": 10485760 },
      "warnings": ["hint"],
      "changes": [
        {
          "path": "assets/hero.png",
          "status": "modified",
          "storage": "lfs",
          "beforeBytes": 1000,
          "afterBytes": 2000,
          "beforeOid": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
          "afterOid": "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
          "versions": 2,
          "pushBytes": 3000,
          "exceedsFileLimit": false
        }
      ],
      "git": {
        "packBytes": 1000000,
        "packComplete": true,
        "packCapBytes": 1000000,
        "exceedsLimit": true,
        "blobBytes": 1200000,
        "blobCount": 1,
        "pointerBytes": 130,
        "files": [
          {
            "oid": "1111111111111111111111111111111111111111",
            "bytes": 1200000,
            "paths": ["src/big.bin"],
            "exceedsFileLimit": false,
            "onRemote": null
          }
        ]
      },
      "lfs": {
        "candidateBytes": 2000,
        "candidateCount": 1,
        "remoteChecked": true,
        "remoteStorage": "R2",
        "uploadBytes": 2000,
        "exceedsLimit": false,
        "files": [
          {
            "oid": "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            "bytes": 2000,
            "paths": ["assets/hero.png"],
            "exceedsFileLimit": false,
            "onRemote": false
          }
        ]
      }
    }
    """;

    [Fact]
    public void InspectionResult_DecodesExceededExit1()
    {
        var result = InspectionResult.Decode(Encoding.UTF8.GetBytes(SampleInspectionJson), exitCode: 1);
        Assert.Equal("exceeded", result.Report.Status);
        Assert.Equal("R2", result.Report.Lfs.RemoteStorageName);
        Assert.Equal(2, result.Report.Files.Count);
        Assert.Equal(FileKind.Git, result.Report.Files[0].Kind);
        var lfsRow = result.Report.Files[1];
        Assert.Equal("modified", result.Report.ChangeFor(lfsRow)?.Status);
    }

    [Fact]
    public void InspectionResult_RejectsWrongExitCodeOrError()
    {
        Assert.Throws<InspectionFailureException>(() =>
            InspectionResult.Decode(Encoding.UTF8.GetBytes(SampleInspectionJson), exitCode: 0));

        var errorJson = """{"schemaVersion":1,"status":"error","error":{"message":"boom"}}""";
        var ex = Assert.Throws<InspectionFailureException>(() =>
            InspectionResult.Decode(Encoding.UTF8.GetBytes(errorJson), exitCode: 2));
        Assert.Equal("boom", ex.Message);
    }

    [Fact]
    public void ByteBudget_ParsesAndClamps()
    {
        Assert.Equal(new ByteBudget(900, ByteUnit.KiB), ByteBudget.Parse("900k"));
        Assert.Equal(new ByteBudget(2, ByteUnit.MiB), ByteBudget.Parse("2 MiB"));
        Assert.Equal(new ByteBudget(1, ByteUnit.GiB), ByteBudget.Parse("1g"));
        Assert.Null(ByteBudget.Parse("abc"));
        Assert.Equal("100m", new ByteBudget(100, ByteUnit.MiB).Argument);
        Assert.Equal("1.5 MiB", ByteFormatter.Format(1536 * 1024));
    }

    [Fact]
    public void SplitDiff_PairsAddedAndRemovedBlocks()
    {
        const string unified = """
            @@ -1,3 +1,4 @@ fn main()
             line1
            -old2
            +new2
            +new3
             line3
            """;
        var diff = new SplitDiff(unified);
        Assert.Equal(2, diff.Added);
        Assert.Equal(1, diff.Removed);
        Assert.Equal(5, diff.Rows.Count);
        Assert.Equal(SplitDiffRowKind.Hunk, diff.Rows[0].Kind);
        Assert.Equal("old2", diff.Rows[2].Left?.Text);
        Assert.Equal("new2", diff.Rows[2].Right?.Text);
        Assert.Null(diff.Rows[3].Left);
        Assert.Equal("new3", diff.Rows[3].Right?.Text);
    }

    [Fact]
    public void S3Setup_ValidatesAndBuildsArgs()
    {
        var setup = new S3Setup
        {
            Service = S3ServiceKind.R2,
            AccountId = "0123456789abcdef0123456789abcdef",
            Bucket = "my-assets",
            Prefix = "yunbox/demo",
        };
        Assert.Null(setup.Validate());
        var args = setup.BuildInitArguments();
        Assert.Contains("--preset", args);
        Assert.Contains("r2", args);
        Assert.Contains("my-assets", args);

        setup.AccountId = "short";
        Assert.NotNull(setup.Validate());
    }

    [Fact]
    public void CommandOutput_ParsesStepMarks()
    {
        var output = new CommandOutput(0, "✓ ok\n! warn\n✗ fail\n- skip\n错误：oops\n  detail");
        var lines = output.ParseLines();
        Assert.Equal(CommandOutputMark.Pass, lines[0].Mark);
        Assert.Equal(CommandOutputMark.Warn, lines[1].Mark);
        Assert.Equal(CommandOutputMark.Fail, lines[2].Mark);
        Assert.Equal(CommandOutputMark.Skip, lines[3].Mark);
        Assert.Equal(CommandOutputMark.Error, lines[4].Mark);
        Assert.Equal(CommandOutputMark.None, lines[5].Mark);
    }

    [Fact]
    public void FreezeStatus_DecodesWeekAndCheck()
    {
        const string json = """
        {
          "schemaVersion": 1,
          "windows": [{ "window": "Mo-Fr 09:00-18:00", "scope": "local", "timeZone": "Asia/Shanghai" }],
          "messages": { "local": "No push" },
          "check": {
            "status": "frozen",
            "weekday": "mon",
            "time": "10:00",
            "timeZone": "Asia/Shanghai",
            "window": "Mo-Fr 09:00-18:00",
            "scope": "local",
            "message": "No push",
            "until": { "weekday": "mon", "time": "18:00", "daysAhead": 0 },
            "pause": null
          },
          "hook": "none",
          "week": [{ "weekday": "mon", "date": "2026-12-28", "spans": [{ "start": "09:00", "end": "18:00" }] }],
          "pauses": []
        }
        """;
        var status = FreezeStatus.Decode(Encoding.UTF8.GetBytes(json), 0);
        Assert.True(status.Check.IsFrozen);
        Assert.True(status.IsUnenforced);
        Assert.Equal(540, status.Week![0].FrozenMinutes);
    }

    [Fact]
    public void DocsLinks_BuildsLocalizedUrls()
    {
        Assert.Contains("guide/freeze#", DocsPage.FreezeSyntax.Url(english: false));
        Assert.EndsWith("/en/guide/freeze#window-syntax", DocsPage.FreezeSyntax.Url(english: true));
    }

    [Fact]
    public void AssetTypes_GroupsPlainFiles()
    {
        const string json = """
        {
          "schemaVersion": 1,
          "status": "ok",
          "categories": [
            { "id": "texture", "label": "贴图", "state": "partial", "extensions": [{ "extension": "png", "pattern": "*.png", "lfs": true, "managed": true, "files": 2, "lfsFiles": 1 }] }
          ],
          "presets": [{ "id": "design", "label": "设计稿", "categories": ["texture"] }],
          "plainFiles": [{ "path": "a.PNG", "category": "texture", "extension": "PNG", "reason": "case" }]
        }
        """;
        var report = AssetTypesReport.Decode(Encoding.UTF8.GetBytes(json), 0);
        Assert.Single(report.PlainFileGroups);
        Assert.Equal("case", report.PlainFileGroups[0].Reason);
        Assert.False(report.IsApplied(report.Presets[0]));
    }
}
