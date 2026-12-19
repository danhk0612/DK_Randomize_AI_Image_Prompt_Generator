using System.Globalization;
using System.Text.RegularExpressions;

namespace DKRandomizeAIImagePromptGenerator.Models;

public sealed record ForgeRegion(string Name, decimal X1, decimal X2, decimal Y1, decimal Y2, decimal W)
{
    public static ForgeRegion[] Parse(string table)
    {
        var rows = new List<ForgeRegion>();
        foreach (var line in table.ReplaceLineEndings("\n").Split('\n'))
        {
            var text = line.Trim().Replace("\\|", "|").TrimEnd('\\').Trim();
            if (text.Length == 0 || text.StartsWith("```") || text.Trim('*', '[', ']').Equals("Forge Couple Advanced", StringComparison.OrdinalIgnoreCase)) continue;
            var cells = text.Trim('|').Split(['|', '\t'], StringSplitOptions.TrimEntries);
            if (cells.Length == 6 && (cells.Skip(1).Take(4).SequenceEqual(["x1", "x2", "y1", "y2"], StringComparer.OrdinalIgnoreCase)
                || cells.All(c => c.Trim(':').Length >= 3 && c.Trim(':').All(ch => ch == '-')))) continue;
            rows.Add(FromCells(cells, rows.Count));
        }
        return rows.ToArray();
    }

    public static ForgeRegion FromCells(string[] cells, int index)
    {
        var error = $"{index + 1}번째 영역";
        if (cells.Length != 6 || cells[0].Length == 0)
            throw new InvalidDataException($"{error}에 이름과 숫자 5개를 입력하세요.");
        decimal Number(int i) => decimal.TryParse(cells[i], NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var value) ? value :
            throw new InvalidDataException($"{error}의 숫자를 확인하세요. 소수점은 . 을 사용합니다.");
        var row = new ForgeRegion(cells[0], Number(1), Number(2), Number(3), Number(4), Number(5));
        if (row.X1 >= row.X2 || row.X2 > 1 || row.Y1 >= row.Y2 || row.Y2 > 1 || row.W > 5)
            throw new InvalidDataException($"{error}의 범위를 확인하세요. 0 ≤ x1 < x2 ≤ 1, 0 ≤ y1 < y2 ≤ 1, 0 ≤ w ≤ 5");
        return row;
    }

    public static bool CoversCanvas(ForgeRegion[] rows)
    {
        var active = rows.Where(r => r.W > 0).ToArray();
        var edges = active.SelectMany(r => new[] { r.X1, r.X2 }).Append(0m).Append(1m).Distinct().Order().ToArray();
        foreach (var x in edges.SkipLast(1))
        {
            decimal bottom = 0;
            foreach (var row in active.Where(r => r.X1 <= x && x < r.X2).OrderBy(r => r.Y1))
            {
                if (row.Y1 > bottom) return false;
                bottom = Math.Max(bottom, row.Y2);
            }
            if (bottom < 1) return false;
        }
        return true;
    }

    public static (string Positive, string Negative, ForgeRegion[] Regions) ParseClipboard(string text)
    {
        var parts = Regex.Split(text.ReplaceLineEndings("\n").Replace("\\*", "*").Replace("\\`", "`"),
            @"(?im)^[ \t]*(?:\*\*|\[)?(Positive|Negative|Forge Couple Advanced)(?:\*\*|\])?[ \t]*\\?[ \t]*$");
        var blocks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < parts.Length; i += 2)
        {
            var lines = parts[i + 1].Split('\n').Select(l => l.TrimEnd('\\'))
                .Where(l => !l.TrimStart().StartsWith("```"));
            blocks[parts[i]] = string.Join(Environment.NewLine, lines).Trim();
        }
        if (!blocks.TryGetValue("Positive", out var positive) || !blocks.TryGetValue("Negative", out var negative))
            throw new InvalidDataException("Positive와 Negative 제목이 포함된 내용을 복사하세요.");
        return (positive, negative, Parse(blocks.GetValueOrDefault("Forge Couple Advanced", "")));
    }
}

public sealed record ForgeSource(Guid Id, string Title, string Positive, ForgeRegion[] Regions,
    int[]? Links = null, string? Output = null);
