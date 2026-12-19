using DKRandomizeAIImagePromptGenerator.Data;
using DKRandomizeAIImagePromptGenerator.Models;
using DKRandomizeAIImagePromptGenerator.Services;
using Microsoft.Data.Sqlite;
using Xunit;

namespace DKRandomizeAIImagePromptGenerator.Tests;

public sealed class ProjectImportTests : IDisposable
{
    private const PromptCategory Category = PromptCategory.Additional;
    private const string One = "scene\nred, hat\ncoat";
    private const string Two = "scene\nred\nhat, coat";
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory();
    private string Root => Path.Combine(_temp.FullName, "export");
    private AppDataPaths Paths => AppDataPaths.Create(Path.Combine(_temp.FullName, "db"));
    private readonly PromptDuplicateService _duplicates = new();

    private async Task<(PromptRepository Db, PromptImportService Import)> OpenAsync()
    {
        var database = new DatabaseService(Paths);
        await database.InitializeAsync();
        var db = new PromptRepository(database);
        return (db, new PromptImportService(db, new ImageStorageService(Paths, database)));
    }

    private string Write(string relative, string positive, string memo = "한글 메모", string tags = "")
    {
        var path = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, $"""
            [Positive]
            {positive}

            [Negative]
            blur

            [Memo]
            {memo}

            [Forge Couple Advanced]
            | 영역 | x1 | x2 | y1 | y2 | w |
            |---|---|---|---|---|---|
            | 공통 | 0.00 | 1.00 | 0.00 | 1.00 | 0.80 |
            | 캐릭터 A (여성) | 0.00 | 0.55 | 0.00 | 1.00 | 1.00 |
            | 캐릭터 B (남성) | 0.45 | 1.00 | 0.00 | 1.00 | 1.00 |
            """ + (tags.Length == 0 ? "" : "\n[Tags]\n" + tags));
        File.WriteAllBytes(Path.ChangeExtension(path, ".png"), System.Text.Encoding.UTF8.GetBytes(relative));
        return path;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MovingTagBetweenRegionsIsNotExact(bool persisted)
    {
        var (db, import) = await OpenAsync();
        var path = Write("one.txt", One);
        var other = await import.InspectContentAsync(Write("two.txt", Two));
        var first = await import.InspectContentAsync(path);
        var one = new PromptItem { Title = first.Title, Category = Category, PositivePrompt = first.PositivePrompt,
            NegativePrompt = first.NegativePrompt, ForgeRegions = first.ForgeRegions };
        if (persisted)
        {
            await import.ImportAsync(path, Category);
            one = Assert.Single(await db.SearchAsync(Category));
        }
        var match = _duplicates.FindBestMatch(other.PositivePrompt, other.NegativePrompt, [one], regions: other.ForgeRegions);
        Assert.False(Assert.IsType<PromptDuplicateMatch>(match).IsExact);
        var two = new PromptItem { Title = other.Title, Category = Category, PositivePrompt = other.PositivePrompt,
            NegativePrompt = other.NegativePrompt, ForgeRegions = other.ForgeRegions };
        Assert.False(Assert.Single(_duplicates.FindPairs([one, two])).IsExact);
        Assert.True(_duplicates.FindBestMatch("SCENE\r\n red , HAT \r\ncoat", "blur", [one], regions: other.ForgeRegions)!.IsExact);
        var changed = other.ForgeRegions.ToArray();
        changed[0] = changed[0] with { W = 1 };
        Assert.Null(_duplicates.FindBestMatch(One, "blur", [one], regions: changed));
        one.ForgeRegions = [];
        Assert.True(_duplicates.FindBestMatch(Two, "blur", [one])!.IsExact);
    }

    private async Task CheckStored(PromptRepository db, string title, string relative, string positive, string memo,
        string? project)
    {
        var item = Assert.IsType<PromptItem>(await db.GetByTitleAsync(Category, title));
        Assert.Equal(positive.ReplaceLineEndings(Environment.NewLine), item.PositivePrompt);
        Assert.Equal("blur", item.NegativePrompt);
        Assert.Equal(memo, item.Memo);
        Assert.Equal(project, item.SourceProject);
        Assert.Equal(new ForgeRegion[]
        {
            new("공통", 0, 1, 0, 1, 0.8m),
            new("캐릭터 A (여성)", 0, 0.55m, 0, 1, 1),
            new("캐릭터 B (남성)", 0.45m, 1, 0, 1, 1)
        }, item.ForgeRegions);
        Assert.NotNull(item.ImagePath);
        Assert.Equal(relative, File.ReadAllText(Path.Combine(Paths.RootDirectory, item.ImagePath)));
        if (project is not null)
        {
            Assert.Single(item.Tags, tag => tag.Equals(project, StringComparison.OrdinalIgnoreCase));
            Assert.Contains(await db.SearchAsync(Category, tag: project), hit => hit.Id == item.Id);
        }
    }

    private static async Task SaveAsync(PromptImportService import, IEnumerable<PromptImportPlan> plans)
    {
        foreach (var plan in plans.Where(plan => plan.CanImport))
        {
            var saved = await import.ImportAsync(plan, Category, PromptImportConflictMode.Fail);
            Assert.Equal(plan.Title, saved.Title);
        }
    }

    [Fact]
    public async Task OrdinaryBatchPreservesRowsAndExcludesOnlyExactCopies()
    {
        var (db, import) = await OpenAsync();
        var first = Write("one.txt", One);
        var second = Write("two.txt", Two);
        var copy = Write("z.txt", One);
        var plans = await import.PreviewAsync([second, copy, first], Category);
        Assert.Equal(new[] { true, true, false }, plans.Select(p => p.CanImport));
        Assert.True(plans[2].Match!.IsExact);
        await SaveAsync(import, plans.Take(1));
        var retry = await import.PreviewFolderAsync(Root, false, Category);
        Assert.Equal(new[] { false, true, false }, retry.Select(p => p.CanImport));
        await SaveAsync(import, retry);
        await CheckStored(db, "one", "one.txt", One, "한글 메모", null);
        await CheckStored(db, "two", "two.txt", Two, "한글 메모", null);
    }

    [Theory]
    [InlineData(false, "scene", "scene (2)")]
    [InlineData(true, "scene (3)", "scene (4)")]
    public async Task NestedProjectsPreserveFilesAndNumberTitles(bool seed, string a, string b)
    {
        var (db, import) = await OpenAsync();
        if (seed)
            foreach (var title in new[] { "scene", "scene (2)" })
                await db.CreateAsync(new PromptItem { Category = Category, Title = title, PositivePrompt = title });

        Write("A/scene.txt", One, "첫 메모", " 공통값, a, A ");
        Write("B/scene.txt", Two, "둘 메모", " 공통값 ");
        Write("B/하위/review.txt", "nested", "하위 메모");
        Write("direct.TXT", "direct");
        File.WriteAllText(Path.Combine(Root, "review.txt"), "# 검토 목록 (선택 해제 항목 포함)\nreport");

        var direct = Assert.Single(await import.PreviewFolderAsync(Root, false, Category));
        Assert.Equal("direct.TXT", direct.RelativePath);
        var plans = await import.PreviewFolderAsync(Root, true, Category);
        Assert.Equal(new[] { "A/scene.txt", "B/scene.txt", "B/하위/review.txt", "direct.TXT" },
            plans.Select(p => p.RelativePath.Replace('\\', '/')));
        Assert.Equal(new[] { a, b, "review", "direct" }, plans.Select(p => p.Title));
        Assert.Equal(new string?[] { "A", "B", "B", null }, plans.Select(p => p.Project));
        Assert.All(plans, p => Assert.True(p.CanImport));
        await SaveAsync(import, plans);
        await CheckStored(db, a, "A/scene.txt", One, "첫 메모", "A");
        await CheckStored(db, b, "B/scene.txt", Two, "둘 메모", "B");
        await CheckStored(db, "review", "B/하위/review.txt", "nested", "하위 메모", "B");
        await CheckStored(db, "direct", "direct.TXT", "direct", "한글 메모", null);
        Assert.Empty((await db.GetByTitleAsync(Category, "direct"))!.Tags);
        Assert.Equal(2, (await db.SearchAsync(Category, tag: "공통값")).Count);
        Assert.Empty((await db.SearchAsync(Category, tag: "하위")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IdenticalProjectsRemainIndependentAfterReopen(bool firstAOnly)
    {
        var (db, import) = await OpenAsync();
        Write("A/scene.txt", One, "A 메모");
        if (firstAOnly) await SaveAsync(import, await import.PreviewFolderAsync(Root, true, Category));
        Write("B/scene.txt", One, "B 메모");
        Write("B/sub/scene.txt", One, "같은 프로젝트");

        var plans = await import.PreviewFolderAsync(Root, true, Category);
        Assert.Equal(new[] { !firstAOnly, true, false }, plans.Select(p => p.CanImport));
        Assert.Equal("scene (2)", plans[1].Title);
        await SaveAsync(import, plans);
        SqliteConnection.ClearAllPools();
        (db, import) = await OpenAsync();
        await CheckStored(db, "scene", "A/scene.txt", One, "A 메모", "A");
        await CheckStored(db, "scene (2)", "B/scene.txt", One, "B 메모", "B");
        var all = await db.SearchAsync(Category);
        Assert.True(Assert.Single(_duplicates.FindPairs(all)).IsExact);
        var again = await import.PreviewFolderAsync(Root, true, Category);
        Assert.All(again, p => Assert.False(p.CanImport));
        Write("C/scene.txt", Two, "다른 내용");
        var added = Assert.Single(await import.PreviewFolderAsync(Root, true, Category), p => p.CanImport);
        Assert.Equal("scene (3)", added.Title);
    }

    [Theory]
    [InlineData("A")]
    [InlineData("Z")]
    public async Task RecursiveRootHasItsOwnDuplicateScopeRegardlessOfOrder(string project)
    {
        var (db, import) = await OpenAsync();
        var relative = $"{project}/scene.txt";
        Write(relative, One);
        Write("middle.txt", One);

        var plans = await import.PreviewFolderAsync(Root, true, Category);
        Assert.Equal(2, plans.Count(p => p.CanImport));
        await SaveAsync(import, plans);

        SqliteConnection.ClearAllPools();
        (db, import) = await OpenAsync();
        await CheckStored(db, "middle", "middle.txt", One, "한글 메모", null);
        await CheckStored(db, "scene", relative, One, "한글 메모", project);
        var again = await import.PreviewFolderAsync(Root, true, Category);
        Assert.Equal(2, again.Count);
        Assert.All(again, plan =>
        {
            Assert.False(plan.CanImport);
            Assert.NotNull(plan.Match);
            Assert.True(plan.Match.IsExact);
            Assert.Equal(plan.Project, plan.Match.Item.SourceProject);
        });
    }

    [Fact]
    public async Task OrdinaryImportsStillCompareAgainstProjectItems()
    {
        var (_, import) = await OpenAsync();
        Write("A/scene.txt", One);
        await SaveAsync(import, await import.PreviewFolderAsync(Root, true, Category));
        var path = Write("middle.txt", One);

        var file = Assert.Single(await import.PreviewAsync([path], Category));
        var folder = Assert.Single(await import.PreviewFolderAsync(Root, false, Category));
        Assert.All(new[] { file, folder }, plan =>
        {
            Assert.False(plan.CanImport);
            Assert.Equal("A", plan.Match?.Item.SourceProject);
        });
    }

    [Fact]
    public async Task OrdinaryOverwriteReplacesProjectSourceAndTags()
    {
        var (db, import) = await OpenAsync();
        Write("A/scene.txt", One, tags: "old");
        await SaveAsync(import, await import.PreviewFolderAsync(Root, true, Category));
        var original = Assert.Single(await db.SearchAsync(Category));
        Assert.Equal("A", original.SourceProject);
        Assert.Contains("old", original.Tags);

        var path = Write("scene.txt", Two);
        var plan = Assert.Single(await import.PreviewAsync([path], Category));
        await import.ImportAsync(plan, Category, PromptImportConflictMode.Overwrite);

        var stored = Assert.Single(await db.SearchAsync(Category));
        Assert.Equal(original.Id, stored.Id);
        Assert.Null(stored.SourceProject);
        Assert.Empty(stored.Tags);
        Assert.Equal(Two.ReplaceLineEndings(Environment.NewLine), stored.PositivePrompt);
    }

    [Fact]
    public async Task TagsAreNotProvenanceAndGapsAreReused()
    {
        var (db, import) = await OpenAsync();
        var path = Write("A/scene.txt", One, tags: "A");
        await import.ImportAsync(path, Category);
        await db.CreateAsync(new PromptItem { Category = Category, Title = "scene (3)", PositivePrompt = "old" });
        var plan = Assert.Single(await import.PreviewFolderAsync(Root, true, Category));
        Assert.True(plan.CanImport);
        Assert.Equal("scene (2)", plan.Title);
        await import.ImportAsync(plan, Category, PromptImportConflictMode.Overwrite);
        Assert.Null((await db.GetByTitleAsync(Category, "scene"))!.SourceProject);
        Assert.False(Assert.Single(await import.PreviewFolderAsync(Root, true, Category)).CanImport);
    }

    [Fact]
    public async Task ReportRequiresBothNameAndHeader()
    {
        var (_, import) = await OpenAsync();
        Directory.CreateDirectory(Root);
        var report = Path.Combine(Root, "REVIEW.TXT");
        File.WriteAllText(report, "# 검토 필요 목록 (2개)");
        File.Copy(report, Path.Combine(Root, "other.txt"));
        var invalid = Assert.Single(await import.PreviewFolderAsync(Root, true, Category));
        Assert.NotNull(invalid.Error);
        File.WriteAllText(report, "invalid");
        Assert.Equal(2, (await import.PreviewFolderAsync(Root, false, Category)).Count(p => p.Error != null));
    }

    [Fact]
    public async Task V4RowsRetainTagsWithoutAcquiringProjectProvenance()
    {
        var (db, import) = await OpenAsync();
        var original = await import.ImportAsync(Write("A/scene.txt", One, tags: "A"), Category);
        await using (var connection = await new DatabaseService(Paths).OpenConnectionAsync())
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "ALTER TABLE PromptItems DROP COLUMN SourceProject; PRAGMA user_version = 4;";
            await command.ExecuteNonQueryAsync();
        }

        (db, import) = await OpenAsync();
        var restored = Assert.Single(await db.SearchAsync(Category));
        Assert.Equal(original.Id, restored.Id);
        Assert.Equal(original.Tags, restored.Tags);
        await CheckStored(db, "scene", "A/scene.txt", One, "한글 메모", null);
        Assert.True(Assert.Single(await import.PreviewFolderAsync(Root, true, Category)).CanImport);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _temp.Delete(true);
    }
}
