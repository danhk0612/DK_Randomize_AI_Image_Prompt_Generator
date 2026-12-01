using DKRandomizeAIImagePromptGenerator.Data;
using DKRandomizeAIImagePromptGenerator.Models;
using DKRandomizeAIImagePromptGenerator.Services;
using DKRandomizeAIImagePromptGenerator.ViewModels;
using Microsoft.Data.Sqlite;
using Xunit;

namespace DKRandomizeAIImagePromptGenerator.Tests;

public sealed class MixerViewModelTests
{
    [Fact]
    public async Task DirectDrawKeepsPoolOrderAndPersistsActiveSubset()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var db = new DatabaseService(AppDataPaths.Create(root));
            await db.InitializeAsync();
            var prompts = new PromptRepository(db);
            var history = new HistoryRepository(db);
            var mixer = new MixerViewModel(prompts, history, new CombinationService());
            foreach (var category in Enum.GetValues<PromptCategory>())
            {
                for (var i = 0; i < 4; i++)
                {
                    await prompts.CreateAsync(new PromptItem { Category = category,
                        Title = $"{category}{i}", PositivePrompt = $"p{category}{i}", NegativePrompt = $"n{category}{i}" });
                }
            }
            await mixer.LoadAsync();
            foreach (var category in Enum.GetValues<PromptCategory>())
            {
                var pool = mixer.GetAvailableItems(category).Take(3).ToArray();
                mixer.SetSelectedItems(category, pool);
                foreach (var item in pool) mixer.SetSelectedItemEnabled(category, item.Id, false);
                mixer.SetRandomCount(category, 2);
                mixer.RandomizeDirectSelection(category);
                Assert.Equal(PromptSelectionMode.Fixed, mixer.GetMode(category));
                Assert.Equal(pool.Select(item => item.Id), mixer.GetSelectedItems(category).Select(item => item.Id));
                Assert.Equal(2, pool.Count(item => item.IsMixerEnabled));
            }
            var sections = mixer.GetCopySections();
            Assert.Equal(3, sections.Count);
            var common = mixer.SelectedArtists.Concat(mixer.SelectedAdditionals).Where(i => i.IsMixerEnabled);
            Assert.Equal(string.Join(Environment.NewLine, common.Select(i => i.PositivePrompt)), sections[0].Positive);
            Assert.Equal(mixer.SelectedCharacters.Where(i => i.IsMixerEnabled).Select(i => i.NegativePrompt),
                sections.Skip(1).Select(s => s.Negative));
            await mixer.SaveHistoryAsync(mixer.PositiveText, mixer.NegativeText);
            var reloaded = new MixerViewModel(prompts, history, new CombinationService());
            await reloaded.LoadAsync();
            reloaded.RestoreFromHistory((await history.GetRecentAsync()).Single());
            Assert.Equal(sections, reloaded.GetCopySections());
            foreach (var category in Enum.GetValues<PromptCategory>())
            {
                Assert.Equal(mixer.GetSelectedItems(category).Select(i => (i.Id, i.IsMixerEnabled)),
                    reloaded.GetSelectedItems(category).Select(i => (i.Id, i.IsMixerEnabled)));
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DirectMultiSelectPreservesOrderAndUsesSingleNewlines()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "DKRandomizeAIImagePromptGenerator.Tests",
            Guid.NewGuid().ToString("N"));

        var database = new DatabaseService(AppDataPaths.Create(root));
        await database.InitializeAsync();

        try
        {
            var prompts = new PromptRepository(database);
            var historyRepository = new HistoryRepository(database);

            var first = new PromptItem
            {
                Category = PromptCategory.Character,
                Title = "First",
                PositivePrompt = "first"
            };
            var second = new PromptItem
            {
                Category = PromptCategory.Character,
                Title = "Second",
                PositivePrompt = "second"
            };

            await prompts.CreateAsync(first);
            await prompts.CreateAsync(second);

            var viewModel = new MixerViewModel(
                prompts,
                historyRepository,
                new CombinationService());
            await viewModel.LoadAsync();

            viewModel.SetSelectedItems(
                PromptCategory.Character,
                new[] { second, first });
            viewModel.SetMode(PromptCategory.Artist, PromptSelectionMode.Disabled);
            viewModel.SetMode(PromptCategory.Additional, PromptSelectionMode.Disabled);

            Assert.Equal(
                new[] { second.Id, first.Id },
                viewModel.SelectedCharacters.Select(item => item.Id).ToArray());
            Assert.Equal(
                $"second{Environment.NewLine}first",
                viewModel.PositiveText);

            Assert.True(viewModel.MoveSelectedItem(PromptCategory.Character, 1, 0));
            Assert.Equal(
                $"first{Environment.NewLine}second",
                viewModel.PositiveText);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DirectDisabledItemStaysRegisteredButIsExcludedFromOutput()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "DKRandomizeAIImagePromptGenerator.Tests",
            Guid.NewGuid().ToString("N"));

        var database = new DatabaseService(AppDataPaths.Create(root));
        await database.InitializeAsync();

        try
        {
            var prompts = new PromptRepository(database);
            var historyRepository = new HistoryRepository(database);

            var first = new PromptItem
            {
                Category = PromptCategory.Character,
                Title = "First",
                PositivePrompt = "first"
            };
            var second = new PromptItem
            {
                Category = PromptCategory.Character,
                Title = "Second",
                PositivePrompt = "second"
            };

            await prompts.CreateAsync(first);
            await prompts.CreateAsync(second);

            var viewModel = new MixerViewModel(
                prompts,
                historyRepository,
                new CombinationService());
            await viewModel.LoadAsync();

            viewModel.SetSelectedItems(
                PromptCategory.Character,
                new[] { first, second });
            viewModel.SetMode(PromptCategory.Artist, PromptSelectionMode.Disabled);
            viewModel.SetMode(PromptCategory.Additional, PromptSelectionMode.Disabled);

            Assert.True(viewModel.SetSelectedItemEnabled(
                PromptCategory.Character,
                second.Id,
                false));

            Assert.Equal(2, viewModel.SelectedCharacters.Count);
            Assert.False(
                viewModel.SelectedCharacters.Single(item => item.Id == second.Id)
                    .IsMixerEnabled);
            Assert.Equal("first", viewModel.PositiveText);

            viewModel.RandomizeCategory(PromptCategory.Artist);

            Assert.Equal(2, viewModel.SelectedCharacters.Count);
            Assert.False(
                viewModel.SelectedCharacters.Single(item => item.Id == second.Id)
                    .IsMixerEnabled);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task RandomCountSelectsMultipleUniquePrompts()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "DKRandomizeAIImagePromptGenerator.Tests",
            Guid.NewGuid().ToString("N"));

        var database = new DatabaseService(AppDataPaths.Create(root));
        await database.InitializeAsync();

        try
        {
            var prompts = new PromptRepository(database);
            var historyRepository = new HistoryRepository(database);

            for (var index = 1; index <= 5; index++)
            {
                await prompts.CreateAsync(new PromptItem
                {
                    Category = PromptCategory.Additional,
                    Title = $"Additional {index}",
                    PositivePrompt = $"additional {index}"
                });
            }

            var viewModel = new MixerViewModel(
                prompts,
                historyRepository,
                new CombinationService());
            await viewModel.LoadAsync();

            viewModel.SetMode(PromptCategory.Character, PromptSelectionMode.Disabled);
            viewModel.SetMode(PromptCategory.Artist, PromptSelectionMode.Disabled);
            viewModel.SetRandomCount(PromptCategory.Additional, 3);
            viewModel.SetMode(PromptCategory.Additional, PromptSelectionMode.Random);

            Assert.Equal(3, viewModel.SelectedAdditionals.Count);
            Assert.Equal(
                3,
                viewModel.SelectedAdditionals.Select(item => item.Id).Distinct().Count());
            Assert.Equal(3, viewModel.PositiveText.Split(Environment.NewLine).Length);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task RandomTagsUseAndSemanticsAndExposeEligibleCount()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "DKRandomizeAIImagePromptGenerator.Tests",
            Guid.NewGuid().ToString("N"));

        var database = new DatabaseService(AppDataPaths.Create(root));
        await database.InitializeAsync();

        try
        {
            var prompts = new PromptRepository(database);
            var historyRepository = new HistoryRepository(database);

            var both = new PromptItem
            {
                Category = PromptCategory.Additional,
                Title = "Both",
                PositivePrompt = "both"
            };
            both.Tags.AddRange(["Outdoor", "Night"]);

            var outdoorOnly = new PromptItem
            {
                Category = PromptCategory.Additional,
                Title = "Outdoor",
                PositivePrompt = "outdoor"
            };
            outdoorOnly.Tags.Add("Outdoor");

            await prompts.CreateAsync(both);
            await prompts.CreateAsync(outdoorOnly);

            var viewModel = new MixerViewModel(
                prompts,
                historyRepository,
                new CombinationService());
            await viewModel.LoadAsync();

            viewModel.SetMode(PromptCategory.Character, PromptSelectionMode.Disabled);
            viewModel.SetMode(PromptCategory.Artist, PromptSelectionMode.Disabled);
            viewModel.SetMode(PromptCategory.Additional, PromptSelectionMode.Random);
            viewModel.SetRandomTags(PromptCategory.Additional, ["outdoor", "NIGHT"]);

            Assert.Equal(1, viewModel.GetRandomCandidateCount(PromptCategory.Additional));
            Assert.Equal(new[] { "outdoor", "NIGHT" }, viewModel.GetRandomTags(PromptCategory.Additional));
            Assert.Single(viewModel.SelectedAdditionals);
            Assert.Equal(both.Id, viewModel.SelectedAdditionals[0].Id);
            Assert.Equal("both", viewModel.PositiveText);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task RestoreFromV3HistoryPreservesMultiSelectEnabledStateModesTagsAndCounts()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "DKRandomizeAIImagePromptGenerator.Tests",
            Guid.NewGuid().ToString("N"));

        var database = new DatabaseService(AppDataPaths.Create(root));
        await database.InitializeAsync();

        try
        {
            var prompts = new PromptRepository(database);
            var historyRepository = new HistoryRepository(database);

            var characterA = new PromptItem
            {
                Category = PromptCategory.Character,
                Title = "Character A",
                PositivePrompt = "character a"
            };
            var characterB = new PromptItem
            {
                Category = PromptCategory.Character,
                Title = "Character B",
                PositivePrompt = "character b"
            };
            var artistA = new PromptItem
            {
                Category = PromptCategory.Artist,
                Title = "Artist A",
                PositivePrompt = "artist a"
            };
            var artistB = new PromptItem
            {
                Category = PromptCategory.Artist,
                Title = "Artist B",
                PositivePrompt = "artist b"
            };
            artistA.Tags.Add("SharedStyle");
            artistB.Tags.Add("SharedStyle");
            var additional = new PromptItem
            {
                Category = PromptCategory.Additional,
                Title = "Additional",
                PositivePrompt = "additional"
            };

            foreach (var prompt in new[] { characterA, characterB, artistA, artistB, additional })
            {
                await prompts.CreateAsync(prompt);
            }

            var history = new CombinationHistory
            {
                CharacterMode = PromptSelectionMode.Fixed,
                ArtistMode = PromptSelectionMode.Random,
                AdditionalMode = PromptSelectionMode.Fixed,
                CharacterRandomCount = 1,
                ArtistRandomCount = 2,
                AdditionalRandomCount = 1,
                PositiveText = "manually edited v2 positive",
                NegativeText = "manually edited v2 negative"
            };
            history.Items.AddRange(
            [
                new CombinationHistoryItem(PromptCategory.Character, characterB.Id, characterB.Title, 0, false),
                new CombinationHistoryItem(PromptCategory.Character, characterA.Id, characterA.Title, 1, true),
                new CombinationHistoryItem(PromptCategory.Artist, artistA.Id, artistA.Title, 0),
                new CombinationHistoryItem(PromptCategory.Artist, artistB.Id, artistB.Title, 1),
                new CombinationHistoryItem(PromptCategory.Additional, additional.Id, additional.Title, 0)
            ]);
            history.SetRandomTags(PromptCategory.Artist, ["SharedStyle"]);

            await historyRepository.SaveAsync(history);
            var stored = await historyRepository.GetByIdAsync(history.Id);
            Assert.NotNull(stored);

            var viewModel = new MixerViewModel(
                prompts,
                historyRepository,
                new CombinationService());
            await viewModel.LoadAsync();
            viewModel.RestoreFromHistory(stored);

            Assert.Equal(
                new[] { characterB.Id, characterA.Id },
                viewModel.SelectedCharacters.Select(item => item.Id).ToArray());
            Assert.Equal(
                new[] { artistA.Id, artistB.Id },
                viewModel.SelectedArtists.Select(item => item.Id).ToArray());
            Assert.Equal(additional.Id, viewModel.SelectedAdditionals.Single().Id);

            Assert.False(viewModel.SelectedCharacters[0].IsMixerEnabled);
            Assert.True(viewModel.SelectedCharacters[1].IsMixerEnabled);
            Assert.Equal(new[] { "SharedStyle" }, viewModel.GetRandomTags(PromptCategory.Artist));

            Assert.Equal(PromptSelectionMode.Fixed, viewModel.CharacterMode);
            Assert.Equal(PromptSelectionMode.Random, viewModel.ArtistMode);
            Assert.Equal(PromptSelectionMode.Fixed, viewModel.AdditionalMode);
            Assert.Equal(2, viewModel.ArtistRandomCount);
            Assert.Equal("manually edited v2 positive", viewModel.PositiveText);
            Assert.Equal("manually edited v2 negative", viewModel.NegativeText);

            viewModel.RandomizeCategory(PromptCategory.Artist);

            Assert.Equal(2, viewModel.SelectedArtists.Count);
            Assert.Equal(2, viewModel.SelectedArtists.Select(item => item.Id).Distinct().Count());
            Assert.Equal(
                new[] { characterB.Id, characterA.Id },
                viewModel.SelectedCharacters.Select(item => item.Id).ToArray());
            Assert.False(viewModel.SelectedCharacters[0].IsMixerEnabled);
            Assert.Equal(additional.Id, viewModel.SelectedAdditionals.Single().Id);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task RestoreFromHistoryKeepsSelectionsButAllowsImmediateReroll()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "DKRandomizeAIImagePromptGenerator.Tests",
            Guid.NewGuid().ToString("N"));

        var database = new DatabaseService(AppDataPaths.Create(root));
        await database.InitializeAsync();

        try
        {
            var prompts = new PromptRepository(database);
            var historyRepository = new HistoryRepository(database);

            var character = new PromptItem
            {
                Category = PromptCategory.Character,
                Title = "Character A",
                PositivePrompt = "character prompt"
            };
            var artist = new PromptItem
            {
                Category = PromptCategory.Artist,
                Title = "Artist A",
                PositivePrompt = "artist prompt"
            };
            var additional = new PromptItem
            {
                Category = PromptCategory.Additional,
                Title = "Additional A",
                PositivePrompt = "additional prompt"
            };

            await prompts.CreateAsync(character);
            await prompts.CreateAsync(artist);
            await prompts.CreateAsync(additional);

            var viewModel = new MixerViewModel(
                prompts,
                historyRepository,
                new CombinationService());
            await viewModel.LoadAsync();

            var history = new CombinationHistory
            {
                CharacterPromptId = character.Id,
                CharacterTitleSnapshot = character.Title,
                ArtistPromptId = artist.Id,
                ArtistTitleSnapshot = artist.Title,
                PositiveText = "manually edited restored text",
                NegativeText = "restored negative"
            };
            history.AdditionalItems.Add(
                new CombinationHistoryAdditional(additional.Id, additional.Title));

            viewModel.RestoreFromHistory(history);

            Assert.Equal(character.Id, viewModel.SelectedCharacter?.Id);
            Assert.Equal(artist.Id, viewModel.SelectedArtist?.Id);
            Assert.Equal(additional.Id, viewModel.SelectedAdditional?.Id);
            Assert.Equal(PromptSelectionMode.Random, viewModel.CharacterMode);
            Assert.Equal(PromptSelectionMode.Random, viewModel.ArtistMode);
            Assert.Equal(PromptSelectionMode.Random, viewModel.AdditionalMode);
            Assert.Equal("manually edited restored text", viewModel.PositiveText);

            viewModel.RandomizeAll();

            Assert.Equal(
                string.Join(Environment.NewLine,
                    "character prompt",
                    "artist prompt",
                    "additional prompt"),
                viewModel.PositiveText);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
