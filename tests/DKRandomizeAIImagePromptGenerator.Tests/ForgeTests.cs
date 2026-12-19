using DKRandomizeAIImagePromptGenerator.Data;
using DKRandomizeAIImagePromptGenerator.Models;
using DKRandomizeAIImagePromptGenerator.Services;
using DKRandomizeAIImagePromptGenerator.ViewModels;
using Microsoft.Data.Sqlite;
using Xunit;

namespace DKRandomizeAIImagePromptGenerator.Tests;

public sealed class ForgeTests
{
    private const string Table = """
        | 영역 | x1 | x2 | y1 | y2 | w |
        |---|---|---|---|---|---|
        | 공통 | 0.00 | 1.00 | 0.00 | 1.00 | 0.80 |
        | 캐릭터 A | 0.00 | 0.55 | 0.00 | 1.00 | 1.00 |
        | 캐릭터 B | 0.45 | 1.00 | 0.00 | 1.00 | 1.00 |
        """;

    [Fact]
    public void ClipboardRecognizesOptionalTable()
    {
        var text = "**Positive**\n```text\nscene\nA\nB\n```\n**Negative**\n```text\nblur\n```";
        Assert.Empty(ForgeRegion.ParseClipboard(text).Regions);
        var result = ForgeRegion.ParseClipboard(text + "\n**Forge Couple Advanced**\n" + Table);
        Assert.Equal("scene\nA\nB", result.Positive.ReplaceLineEndings("\n"));
        Assert.Equal("blur", result.Negative);
        Assert.Equal(3, result.Regions.Length);
        Assert.Equal(0.8m, result.Regions[0].W);
        Assert.True(ForgeRegion.CoversCanvas(result.Regions[1..]));
        Assert.False(ForgeRegion.CoversCanvas(result.Regions[2..]));
    }

    [Fact]
    public void RenderedClipboardUsesTabsAndPlainHeadings()
    {
        var data = ForgeRegion.ParseClipboard("Positive\nscene\nNegative\nblur\nForge Couple Advanced\n" +
            "영역\tx1\tx2\ty1\ty2\tw\n공통\t0\t1\t0\t1\t0.8");
        Assert.Equal("공통", Assert.Single(data.Regions).Name);
        Assert.Equal("blur", data.Negative);
    }

    [Theory]
    [InlineData("A|0|0|0|1|1")]
    [InlineData("A|0|1|0|2|1")]
    [InlineData("A|0|1|0|1|5.1")]
    [InlineData("A|0|1|0|1|-1")]
    [InlineData("A|0|1|0|1")]
    public void InvalidRowsAreRejected(string text) =>
        Assert.Throws<InvalidDataException>(() => ForgeRegion.Parse(text));

    [Fact]
    public async Task ImportMixRestoreAndRemove()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var paths = AppDataPaths.Create(root.FullName);
            var db = new DatabaseService(paths);
            await db.InitializeAsync();
            var prompts = new PromptRepository(db);
            var importer = new PromptImportService(prompts, new ImageStorageService(paths, db));
            var file = Path.Combine(root.FullName, "scene.txt");
            await File.WriteAllTextAsync(file, "[Positive]\nscene\nA\nB\n[Negative]\nblur\n[Forge Couple Advanced]\n" + Table);
            var item = await importer.ImportAsync(file, PromptCategory.Additional);
            var stored = Assert.Single(await prompts.SearchAsync());
            Assert.Equal(ForgeRegion.Parse(Table), stored.ForgeRegions);
            Assert.Null(new PromptDuplicateService().FindBestMatch(item.PositivePrompt, "blur", [stored]));
            var history = new HistoryRepository(db);
            var mixer = new MixerViewModel(prompts, history, new CombinationService());
            mixer.SelectedAdditionals.Add(stored);
            mixer.SelectedArtists.Add(new() { Title = "style", Category = PromptCategory.Artist, PositivePrompt = "ink" });
            mixer.SelectedCharacters.Add(new() { Title = "one", Category = PromptCategory.Character, PositivePrompt = "red" });
            mixer.SelectedCharacters.Add(new() { Title = "two", Category = PromptCategory.Character, PositivePrompt = "blue" });
            var source = Assert.Single(mixer.GetForgeSources());
            Assert.Equal("ink, scene\nblue, A\nred, B", mixer.ComposeForge(source, [0, 2, 1])?.ReplaceLineEndings("\n"));
            Assert.Null(mixer.ComposeForge(source with { Positive = "one line" }, [0, 1, 2]));
            mixer.SelectedCharacters.Clear();
            mixer.SelectedArtists.Clear();
            await mixer.SaveHistoryAsync("scene", "blur");
            stored.IsMixerEnabled = false;
            Assert.Empty(mixer.GetForgeSources());
            stored.ForgeRegions = [];
            await prompts.UpdateAsync(stored);
            Assert.Empty(Assert.Single(await prompts.SearchAsync()).ForgeRegions);
            var snapshot = Assert.Single(await history.GetRecentAsync()).ForgeSnapshot;
            Assert.Equal(item.ForgeRegions, snapshot!.Regions);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            root.Delete(true);
        }
    }
}
