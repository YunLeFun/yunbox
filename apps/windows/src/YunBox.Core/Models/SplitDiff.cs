using System.Text.RegularExpressions;

namespace YunBox.Core.Models;

public sealed record DiffCell(int Number, string Text, bool Changed);

public enum SplitDiffRowKind
{
    Hunk,
    Note,
    Lines,
}

public sealed record SplitDiffRow(
    SplitDiffRowKind Kind,
    string? HeaderText = null,
    DiffCell? Left = null,
    DiffCell? Right = null);

/// <summary>Parses unified git diff output (starting at the first hunk) into paired side-by-side rows.</summary>
public sealed class SplitDiff
{
    private static readonly Regex HunkRegex = new(@"^@@ -(\d+)(?:,\d+)? \+(\d+)", RegexOptions.Compiled);

    public IReadOnlyList<SplitDiffRow> Rows { get; }
    public int Added { get; }
    public int Removed { get; }

    public SplitDiff(string unified)
    {
        var rows = new List<SplitDiffRow>();
        var removedBlock = new List<DiffCell>();
        var addedBlock = new List<DiffCell>();
        var oldLine = 1;
        var newLine = 1;
        var added = 0;
        var removed = 0;

        void Flush()
        {
            var max = Math.Max(removedBlock.Count, addedBlock.Count);
            for (var i = 0; i < max; i++)
            {
                rows.Add(new SplitDiffRow(
                    SplitDiffRowKind.Lines,
                    Left: i < removedBlock.Count ? removedBlock[i] : null,
                    Right: i < addedBlock.Count ? addedBlock[i] : null));
            }
            removedBlock.Clear();
            addedBlock.Clear();
        }

        var normalized = unified.Replace("\r\n", "\n");
        foreach (var line in normalized.Split('\n'))
        {
            if (line.Length == 0) continue;
            var content = line[1..];
            switch (line[0])
            {
                case '@':
                    Flush();
                    var match = HunkRegex.Match(line);
                    if (match.Success)
                    {
                        if (int.TryParse(match.Groups[1].Value, out var o)) oldLine = o;
                        if (int.TryParse(match.Groups[2].Value, out var n)) newLine = n;
                    }
                    rows.Add(new SplitDiffRow(SplitDiffRowKind.Hunk, HeaderText: line));
                    break;
                case '-':
                    removedBlock.Add(new DiffCell(oldLine++, content, Changed: true));
                    removed++;
                    break;
                case '+':
                    addedBlock.Add(new DiffCell(newLine++, content, Changed: true));
                    added++;
                    break;
                case '\\':
                    Flush();
                    rows.Add(new SplitDiffRow(SplitDiffRowKind.Note, HeaderText: line));
                    break;
                case ' ':
                    Flush();
                    rows.Add(new SplitDiffRow(
                        SplitDiffRowKind.Lines,
                        Left: new DiffCell(oldLine++, content, Changed: false),
                        Right: new DiffCell(newLine++, content, Changed: false)));
                    break;
            }
        }

        Flush();
        Rows = rows;
        Added = added;
        Removed = removed;
    }
}
