using System.Collections.ObjectModel;
using DKRandomizeAIImagePromptGenerator.Data;
using DKRandomizeAIImagePromptGenerator.Models;
using DKRandomizeAIImagePromptGenerator.Services;

namespace DKRandomizeAIImagePromptGenerator.ViewModels;

public sealed class MixerViewModel
{
    private readonly PromptRepository _prompts;
    private readonly HistoryRepository _history;
    private readonly CombinationService _combinationService;
    private readonly List<string> _characterRandomTags = [];
    private readonly List<string> _artistRandomTags = [];
    private readonly List<string> _additionalRandomTags = [];

    public MixerViewModel(
        PromptRepository prompts,
        HistoryRepository history,
        CombinationService combinationService)
    {
        _prompts = prompts;
        _history = history;
        _combinationService = combinationService;
    }

    public ObservableCollection<PromptItem> CharacterItems { get; } = [];

    public ObservableCollection<PromptItem> ArtistItems { get; } = [];

    public ObservableCollection<PromptItem> AdditionalItems { get; } = [];

    public ObservableCollection<PromptItem> SelectedCharacters { get; } = [];

    public ObservableCollection<PromptItem> SelectedArtists { get; } = [];

    public ObservableCollection<PromptItem> SelectedAdditionals { get; } = [];

    public PromptSelectionMode CharacterMode { get; private set; } = PromptSelectionMode.Random;

    public PromptSelectionMode ArtistMode { get; private set; } = PromptSelectionMode.Random;

    public PromptSelectionMode AdditionalMode { get; private set; } = PromptSelectionMode.Random;

    public int CharacterRandomCount { get; private set; } = 1;

    public int ArtistRandomCount { get; private set; } = 1;

    public int AdditionalRandomCount { get; private set; } = 1;

    // Compatibility accessors while the WPF UI is migrated to multi-select.
    public PromptItem? SelectedCharacter => SelectedCharacters.FirstOrDefault();

    public PromptItem? SelectedArtist => SelectedArtists.FirstOrDefault();

    public PromptItem? SelectedAdditional => SelectedAdditionals.FirstOrDefault();

    public string PositiveText { get; private set; } = string.Empty;

    public string NegativeText { get; private set; } = string.Empty;

    public async Task LoadAsync()
    {
        await LoadCategoryAsync(CharacterItems, PromptCategory.Character);
        await LoadCategoryAsync(ArtistItems, PromptCategory.Artist);
        await LoadCategoryAsync(AdditionalItems, PromptCategory.Additional);
        RandomizeAll();
    }

    public IReadOnlyList<PromptItem> GetAvailableItems(PromptCategory category) =>
        GetAvailableCollection(category).ToArray();

    public IReadOnlyList<PromptItem> GetSelectedItems(PromptCategory category) =>
        GetSelectedCollection(category).ToArray();

    public PromptSelectionMode GetMode(PromptCategory category) => category switch
    {
        PromptCategory.Character => CharacterMode,
        PromptCategory.Artist => ArtistMode,
        PromptCategory.Additional => AdditionalMode,
        _ => PromptSelectionMode.Disabled
    };

    public int GetRandomCount(PromptCategory category) => category switch
    {
        PromptCategory.Character => CharacterRandomCount,
        PromptCategory.Artist => ArtistRandomCount,
        PromptCategory.Additional => AdditionalRandomCount,
        _ => 1
    };

    public IReadOnlyList<string> GetRandomTags(PromptCategory category) =>
        GetRandomTagList(category).ToArray();

    public IReadOnlyList<string> GetAvailableTags(PromptCategory category) =>
        GetAvailableCollection(category)
            .SelectMany(item => item.Tags)
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Select(tag => tag.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(tag => tag, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

    public int GetRandomCandidateCount(PromptCategory category)
    {
        var requiredTags = GetRandomTagList(category);
        return GetAvailableCollection(category)
            .Count(item => requiredTags.Count == 0 || requiredTags.All(requiredTag =>
                item.Tags.Any(tag =>
                    string.Equals(tag, requiredTag, StringComparison.OrdinalIgnoreCase))));
    }

    public void SetRandomTags(PromptCategory category, IEnumerable<string> tags)
    {
        SetRandomTagsValue(category, tags);

        if (GetMode(category) == PromptSelectionMode.Random)
        {
            RandomizeCategory(category);
        }
    }

    public void RestoreFromHistory(CombinationHistory history)
    {
        RestoreCategoryFromHistory(history, PromptCategory.Character);
        RestoreCategoryFromHistory(history, PromptCategory.Artist);
        RestoreCategoryFromHistory(history, PromptCategory.Additional);

        CharacterMode = history.CharacterMode;
        ArtistMode = history.ArtistMode;
        AdditionalMode = history.AdditionalMode;
        CharacterRandomCount = Math.Max(1, history.CharacterRandomCount);
        ArtistRandomCount = Math.Max(1, history.ArtistRandomCount);
        AdditionalRandomCount = Math.Max(1, history.AdditionalRandomCount);
        SetRandomTagsValue(PromptCategory.Character, history.GetRandomTags(PromptCategory.Character));
        SetRandomTagsValue(PromptCategory.Artist, history.GetRandomTags(PromptCategory.Artist));
        SetRandomTagsValue(PromptCategory.Additional, history.GetRandomTags(PromptCategory.Additional));

        PositiveText = history.PositiveText;
        NegativeText = history.NegativeText;
    }

    public void SetMode(PromptCategory category, PromptSelectionMode mode)
    {
        SetModeValue(category, mode);

        if (mode == PromptSelectionMode.Disabled)
        {
            GetSelectedCollection(category).Clear();
            RecomposeCurrent();
            return;
        }

        if (mode == PromptSelectionMode.Random)
        {
            RandomizeCategory(category);
            return;
        }

        RecomposeCurrent();
    }

    public void SetRandomCount(PromptCategory category, int count)
    {
        count = Math.Max(1, count);

        switch (category)
        {
            case PromptCategory.Character:
                CharacterRandomCount = count;
                break;
            case PromptCategory.Artist:
                ArtistRandomCount = count;
                break;
            case PromptCategory.Additional:
                AdditionalRandomCount = count;
                break;
        }

        if (GetMode(category) == PromptSelectionMode.Random)
        {
            RandomizeCategory(category);
        }
    }

    public void SetSelectedItems(
        PromptCategory category,
        IEnumerable<PromptItem> items,
        bool switchToDirectMode = true)
    {
        var selected = GetSelectedCollection(category);
        var enabledById = selected.ToDictionary(item => item.Id, item => item.IsMixerEnabled);
        var normalized = items
            .Where(item => item.Category == category)
            .GroupBy(item => item.Id)
            .Select(group => group.First())
            .ToArray();

        selected.Clear();
        foreach (var item in normalized)
        {
            item.IsMixerEnabled = enabledById.TryGetValue(item.Id, out var enabled)
                ? enabled
                : true;
            selected.Add(item);
        }

        if (switchToDirectMode)
        {
            SetModeValue(category, PromptSelectionMode.Fixed);
        }

        RecomposeCurrent();
    }

    public bool AddSelectedItem(
        PromptCategory category,
        PromptItem item,
        bool switchToDirectMode = true)
    {
        if (item.Category != category)
        {
            return false;
        }

        UpsertAvailableItem(item);

        var selected = GetSelectedCollection(category);
        if (selected.Any(existing => existing.Id == item.Id))
        {
            return false;
        }

        item.IsMixerEnabled = true;
        selected.Add(item);

        if (switchToDirectMode)
        {
            SetModeValue(category, PromptSelectionMode.Fixed);
        }

        RecomposeCurrent();
        return true;
    }

    public bool UpsertAvailableItem(PromptItem item)
    {
        var available = GetAvailableCollection(item.Category);
        var availableIndex = IndexOfPrompt(available, item.Id);

        if (availableIndex >= 0)
        {
            available[availableIndex] = item;
        }
        else
        {
            available.Add(item);
        }

        var selected = GetSelectedCollection(item.Category);
        var selectedIndex = IndexOfPrompt(selected, item.Id);
        if (selectedIndex >= 0)
        {
            item.IsMixerEnabled = selected[selectedIndex].IsMixerEnabled;
            selected[selectedIndex] = item;
            RecomposeCurrent();
            return true;
        }

        return false;
    }

    public bool RemoveAvailableItem(PromptCategory category, Guid promptId)
    {
        var available = GetAvailableCollection(category);
        var availableIndex = IndexOfPrompt(available, promptId);
        if (availableIndex >= 0)
        {
            available.RemoveAt(availableIndex);
        }

        var selected = GetSelectedCollection(category);
        var selectedIndex = IndexOfPrompt(selected, promptId);
        if (selectedIndex < 0)
        {
            return availableIndex >= 0;
        }

        selected.RemoveAt(selectedIndex);
        RecomposeCurrent();
        return true;
    }

    public bool RemoveSelectedItem(PromptCategory category, Guid promptId)
    {
        var selected = GetSelectedCollection(category);
        var item = selected.FirstOrDefault(candidate => candidate.Id == promptId);
        if (item is null)
        {
            return false;
        }

        selected.Remove(item);
        RecomposeCurrent();
        return true;
    }

    public bool SetSelectedItemEnabled(
        PromptCategory category,
        Guid promptId,
        bool isEnabled)
    {
        var item = GetSelectedCollection(category)
            .FirstOrDefault(candidate => candidate.Id == promptId);
        if (item is null)
        {
            return false;
        }

        item.IsMixerEnabled = isEnabled;
        RecomposeCurrent();
        return true;
    }

    public bool MoveSelectedItem(PromptCategory category, int fromIndex, int toIndex)
    {
        var selected = GetSelectedCollection(category);

        if (fromIndex < 0 ||
            fromIndex >= selected.Count ||
            toIndex < 0 ||
            toIndex >= selected.Count ||
            fromIndex == toIndex)
        {
            return false;
        }

        selected.Move(fromIndex, toIndex);
        RecomposeCurrent();
        return true;
    }

    // Compatibility wrapper for the previous single-select UI.
    public void SetSelectedItem(PromptCategory category, PromptItem? item)
    {
        SetSelectedItems(
            category,
            item is null ? Array.Empty<PromptItem>() : new[] { item });
    }

    public void RandomizeAll()
    {
        var result = _combinationService.Combine(
            GetAllItems(),
            new PromptCombinationRequest(
                BuildSelection(PromptCategory.Character, allowRandom: true),
                BuildSelection(PromptCategory.Artist, allowRandom: true),
                BuildSelection(PromptCategory.Additional, allowRandom: true)));

        Apply(result);
    }

    public void RandomizeDirectSelection(PromptCategory category)
    {
        if (GetMode(category) != PromptSelectionMode.Fixed) return;
        var selected = GetSelectedCollection(category);
        var pool = selected.ToArray();
        Random.Shared.Shuffle(pool);
        var active = pool.Take(GetRandomCount(category)).Select(item => item.Id).ToHashSet();
        foreach (var item in selected)
        {
            item.IsMixerEnabled = active.Contains(item.Id);
        }
        RecomposeCurrent();
    }

    private IEnumerable<PromptItem> Active(PromptCategory category) =>
        GetSelectedCollection(category).Where(item =>
            GetMode(category) != PromptSelectionMode.Disabled && item.IsMixerEnabled);

    public ForgeSource[] GetForgeSources() => Active(PromptCategory.Additional)
        .Where(item => item.ForgeRegions.Length > 0)
        .Select(item => new ForgeSource(item.Id, item.Title, item.PositivePrompt, item.ForgeRegions))
        .ToArray();

    public PromptItem[] ForgeCharacters => Active(PromptCategory.Character).ToArray();

    // -1 leaves a line unchanged, 0 adds common prompts, 1..N refer to active characters.
    public string? ComposeForge(ForgeSource source, int[] links)
    {
        var lines = source.Positive.Trim().ReplaceLineEndings("\n").Split('\n');
        if (lines.Length != source.Regions.Length || links.Length != lines.Length) return null;
        var characters = ForgeCharacters;
        var common = Active(PromptCategory.Artist).Concat(Active(PromptCategory.Additional)
            .Where(item => item.Id != source.Id && item.ForgeRegions.Length == 0));
        for (int i = 0; i < lines.Length; i++)
        {
            if (links[i] > characters.Length) return null;
            IEnumerable<PromptItem> prefix = links[i] switch
            {
                0 => common,
                > 0 => [characters[links[i] - 1]],
                _ => []
            };
            lines[i] = string.Join(", ", prefix.Select(item => item.PositivePrompt).Append(lines[i])
                .SelectMany(text => text.ReplaceLineEndings("\n").Split('\n'))
                .Select(text => text.Trim().TrimEnd(',')).Where(text => text.Length > 0));
            if (lines[i].Length == 0) return null;
        }
        return string.Join(Environment.NewLine, lines);
    }

    public IReadOnlyList<MixerCopySection> GetCopySections()
    {

        var common = Active(PromptCategory.Artist).Concat(Active(PromptCategory.Additional)).ToArray();
        var sections = new List<MixerCopySection>();
        if (common.Length > 0)
        {
            sections.Add(new("공통", CombinationService.Compose(common, item => item.PositivePrompt),
                CombinationService.Compose(common, item => item.NegativePrompt)));
        }
        foreach (var (character, index) in Active(PromptCategory.Character).Select((item, i) => (item, i)))
        {
            sections.Add(new($"캐릭터 {index + 1} · {character.Title}",
                character.PositivePrompt.Trim(), character.NegativePrompt.Trim()));
        }
        return sections;
    }

    public void RandomizeCategory(PromptCategory category)
    {
        var result = _combinationService.Combine(
            GetAllItems(),
            new PromptCombinationRequest(
                BuildSelection(
                    PromptCategory.Character,
                    allowRandom: category == PromptCategory.Character),
                BuildSelection(
                    PromptCategory.Artist,
                    allowRandom: category == PromptCategory.Artist),
                BuildSelection(
                    PromptCategory.Additional,
                    allowRandom: category == PromptCategory.Additional)));

        Apply(result);
    }

    public async Task SaveHistoryAsync(string positiveText, string negativeText, ForgeSource? forge = null)
    {
        var record = new CombinationHistory
        {
            CharacterPromptId = SelectedCharacter?.Id,
            CharacterTitleSnapshot = SelectedCharacter?.Title,
            ArtistPromptId = SelectedArtist?.Id,
            ArtistTitleSnapshot = SelectedArtist?.Title,
            CharacterMode = CharacterMode,
            ArtistMode = ArtistMode,
            AdditionalMode = AdditionalMode,
            CharacterRandomCount = CharacterRandomCount,
            ArtistRandomCount = ArtistRandomCount,
            AdditionalRandomCount = AdditionalRandomCount,
            ForgeSnapshot = forge ?? GetForgeSources().FirstOrDefault(),
            PositiveText = positiveText,
            NegativeText = negativeText
        };

        record.SetRandomTags(PromptCategory.Character, GetRandomTags(PromptCategory.Character));
        record.SetRandomTags(PromptCategory.Artist, GetRandomTags(PromptCategory.Artist));
        record.SetRandomTags(PromptCategory.Additional, GetRandomTags(PromptCategory.Additional));

        AddHistoryItems(record, PromptCategory.Character, SelectedCharacters);
        AddHistoryItems(record, PromptCategory.Artist, SelectedArtists);
        AddHistoryItems(record, PromptCategory.Additional, SelectedAdditionals);

        record.AdditionalItems.AddRange(
            SelectedAdditionals.Select(item =>
                new CombinationHistoryAdditional(item.Id, item.Title)));

        await _history.SaveAsync(record);
    }

    private async Task LoadCategoryAsync(
        ObservableCollection<PromptItem> target,
        PromptCategory category)
    {
        var items = await _prompts.SearchAsync(category);
        target.Clear();
        foreach (var item in items)
        {
            item.IsMixerEnabled = true;
            target.Add(item);
        }
    }

    private void RestoreCategoryFromHistory(
        CombinationHistory history,
        PromptCategory category)
    {
        var available = GetAvailableCollection(category);
        var selected = GetSelectedCollection(category);
        selected.Clear();

        var historyItems = history.GetItems(category);
        if (historyItems.Count > 0)
        {
            foreach (var historyItem in historyItems)
            {
                if (historyItem.PromptId is not Guid id)
                {
                    continue;
                }

                var item = available.FirstOrDefault(candidate => candidate.Id == id);
                if (item is not null)
                {
                    item.IsMixerEnabled = historyItem.IsEnabled;
                    selected.Add(item);
                }
            }

            return;
        }

        // Compatibility for in-memory V1 history objects not loaded through schema v2.
        IEnumerable<Guid?> legacyIds = category switch
        {
            PromptCategory.Character => new[] { history.CharacterPromptId },
            PromptCategory.Artist => new[] { history.ArtistPromptId },
            PromptCategory.Additional => history.AdditionalItems.Select(item => item.PromptId),
            _ => Array.Empty<Guid?>()
        };

        foreach (var id in legacyIds.OfType<Guid>())
        {
            var item = available.FirstOrDefault(candidate => candidate.Id == id);
            if (item is not null)
            {
                selected.Add(item);
            }
        }
    }

    public void RecomposeCurrent()
    {
        var result = _combinationService.Combine(
            GetAllItems(),
            new PromptCombinationRequest(
                StableSelection(PromptCategory.Character),
                StableSelection(PromptCategory.Artist),
                StableSelection(PromptCategory.Additional)));

        PositiveText = result.PositiveText;
        NegativeText = result.NegativeText;
    }

    private IReadOnlyCollection<PromptItem> GetAllItems() =>
        CharacterItems.Concat(ArtistItems).Concat(AdditionalItems).ToArray();

    private PromptSelection BuildSelection(
        PromptCategory category,
        bool allowRandom)
    {
        var mode = GetMode(category);
        var selected = GetSelectedCollection(category);

        if (mode == PromptSelectionMode.Disabled)
        {
            return new PromptSelection(category, PromptSelectionMode.Disabled);
        }

        if (mode == PromptSelectionMode.Random && allowRandom)
        {
            return new PromptSelection(
                category,
                PromptSelectionMode.Random,
                fixedPromptId: null,
                randomCount: GetRandomCount(category),
                requiredTags: GetRandomTags(category));
        }

        return new PromptSelection(
            category,
            PromptSelectionMode.Fixed,
            selected
                .Where(item => item.IsMixerEnabled)
                .Select(item => item.Id)
                .ToArray());
    }

    private PromptSelection StableSelection(PromptCategory category)
    {
        if (GetMode(category) == PromptSelectionMode.Disabled)
        {
            return new PromptSelection(category, PromptSelectionMode.Disabled);
        }

        var selected = GetSelectedCollection(category);
        return new PromptSelection(
            category,
            PromptSelectionMode.Fixed,
            selected
                .Where(item =>
                    GetMode(category) != PromptSelectionMode.Fixed ||
                    item.IsMixerEnabled)
                .Select(item => item.Id)
                .ToArray());
    }

    private void Apply(PromptCombination combination)
    {
        if (CharacterMode == PromptSelectionMode.Random)
        {
            ReplaceSelected(SelectedCharacters, combination.CharacterItems);
        }

        if (ArtistMode == PromptSelectionMode.Random)
        {
            ReplaceSelected(SelectedArtists, combination.ArtistItems);
        }

        if (AdditionalMode == PromptSelectionMode.Random)
        {
            ReplaceSelected(SelectedAdditionals, combination.AdditionalItems);
        }

        PositiveText = combination.PositiveText;
        NegativeText = combination.NegativeText;
    }

    private static void ReplaceSelected(
        ObservableCollection<PromptItem> target,
        IReadOnlyList<PromptItem> items)
    {
        target.Clear();
        foreach (var item in items)
        {
            item.IsMixerEnabled = true;
            target.Add(item);
        }
    }

    private static void AddHistoryItems(
        CombinationHistory history,
        PromptCategory category,
        IEnumerable<PromptItem> items)
    {
        history.Items.AddRange(
            items.Select((item, index) =>
                new CombinationHistoryItem(
                    category,
                    item.Id,
                    item.Title,
                    index,
                    item.IsMixerEnabled)));
    }

    private ObservableCollection<PromptItem> GetAvailableCollection(
        PromptCategory category) => category switch
    {
        PromptCategory.Character => CharacterItems,
        PromptCategory.Artist => ArtistItems,
        PromptCategory.Additional => AdditionalItems,
        _ => throw new ArgumentOutOfRangeException(nameof(category))
    };

    private ObservableCollection<PromptItem> GetSelectedCollection(
        PromptCategory category) => category switch
    {
        PromptCategory.Character => SelectedCharacters,
        PromptCategory.Artist => SelectedArtists,
        PromptCategory.Additional => SelectedAdditionals,
        _ => throw new ArgumentOutOfRangeException(nameof(category))
    };

    private List<string> GetRandomTagList(PromptCategory category) => category switch
    {
        PromptCategory.Character => _characterRandomTags,
        PromptCategory.Artist => _artistRandomTags,
        PromptCategory.Additional => _additionalRandomTags,
        _ => throw new ArgumentOutOfRangeException(nameof(category))
    };

    private void SetRandomTagsValue(
        PromptCategory category,
        IEnumerable<string> tags)
    {
        var target = GetRandomTagList(category);
        target.Clear();
        target.AddRange(
            tags.Where(tag => !string.IsNullOrWhiteSpace(tag))
                .Select(tag => tag.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase));
    }

    private static int IndexOfPrompt(
        ObservableCollection<PromptItem> items,
        Guid promptId)
    {
        for (var index = 0; index < items.Count; index++)
        {
            if (items[index].Id == promptId)
            {
                return index;
            }
        }

        return -1;
    }

    private void SetModeValue(PromptCategory category, PromptSelectionMode mode)
    {
        switch (category)
        {
            case PromptCategory.Character:
                CharacterMode = mode;
                break;
            case PromptCategory.Artist:
                ArtistMode = mode;
                break;
            case PromptCategory.Additional:
                AdditionalMode = mode;
                break;
        }
    }
}

public sealed record MixerCopySection(string Title, string Positive, string Negative)
{
    public bool HasPositive => Positive.Length > 0;
    public bool HasNegative => Negative.Length > 0;
}
