using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DKRandomizeAIImagePromptGenerator.Models;
using DKRandomizeAIImagePromptGenerator.ViewModels;
using DKRandomizeAIImagePromptGenerator.Wpf.Services;

namespace DKRandomizeAIImagePromptGenerator.Wpf.Views;

public partial class MixerView : UserControl
{
    private bool _initialized;
    private bool _syncing;
    private bool _hasLoaded;
    private Point _dragStartPoint;
    private ListBox? _dragSourceList;
    private PromptItem? _draggedPrompt;
    private readonly Dictionary<PromptCategory, string> _pickerSearchQueries = [];

    public MixerView()
    {
        var app = (App)Application.Current;
        ViewModel = new MixerViewModel(app.Prompts, app.History, app.Combination);

        InitializeComponent();
        DataContext = ViewModel;

        CharacterSelectedList.ItemsSource = ViewModel.SelectedCharacters;
        ArtistSelectedList.ItemsSource = ViewModel.SelectedArtists;
        AdditionalSelectedList.ItemsSource = ViewModel.SelectedAdditionals;

        WheelScrollService.Enable(RootScrollViewer);
        Loaded += MixerView_Loaded;
        SizeChanged += MixerView_SizeChanged;
        _initialized = true;
    }

    public MixerViewModel ViewModel { get; }

    private async void MixerView_Loaded(object sender, RoutedEventArgs e)
    {
        ApplyResponsiveCardLayout(ActualWidth);

        var firstLoad = !_hasLoaded;
        if (firstLoad)
        {
            await ViewModel.LoadAsync();
            _hasLoaded = true;
        }

        var app = (App)Application.Current;
        if (app.PendingHistoryRestore is CombinationHistory history)
        {
            ViewModel.RestoreFromHistory(history);
            app.PendingHistoryRestore = null;
            SyncControls();
            if (history.ForgeSnapshot is { } snapshot) SyncForge(snapshot);
            // Keep the editable history snapshot; later library edits compare against the source composition.
            ViewModel.RecomposeCurrent();
            return;
        }

        if (firstLoad)
        {
            SyncControls();
        }
    }

    public bool AddPromptFromLibrary(PromptItem item)
    {
        var added = ViewModel.AddSelectedItem(item.Category, item, switchToDirectMode: true);
        SyncControls();
        return added;
    }

    public void NotifyPromptChanged(PromptItem item)
    {
        var previousPositive = ViewModel.PositiveText;
        var previousNegative = ViewModel.NegativeText;
        if (!ViewModel.UpsertAvailableItem(item)) return;

        bool keepPositive = PositiveOutput.Text != previousPositive;
        bool keepNegative = NegativeOutput.Text != previousNegative;
        if (!keepPositive) PositiveOutput.Text = ViewModel.PositiveText;
        if (!keepNegative) NegativeOutput.Text = ViewModel.NegativeText;
        if ((keepPositive && previousPositive != ViewModel.PositiveText) ||
            (keepNegative && previousNegative != ViewModel.NegativeText))
        {
            RecomposeButton.Visibility = Visibility.Visible;
        }
        SyncControls(refreshOutputs: false);
    }

    public void NotifyPromptDeleted(PromptItem item)
    {
        var wasSelected = ViewModel
            .GetSelectedItems(item.Category)
            .Any(selected => selected.Id == item.Id);

        ViewModel.RemoveAvailableItem(item.Category, item.Id);

        if (wasSelected)
        {
            SyncControls();
        }
    }

    private void MixerView_SizeChanged(object sender, SizeChangedEventArgs e) =>
        ApplyResponsiveCardLayout(e.NewSize.Width);

    private void ApplyResponsiveCardLayout(double availableWidth)
    {
        Grid.SetColumnSpan(CharacterCard, 1);
        Grid.SetColumnSpan(ArtistCard, 1);
        Grid.SetColumnSpan(AdditionalCard, 1);

        CharacterCard.Margin = new Thickness(0);
        ArtistCard.Margin = new Thickness(0);
        AdditionalCard.Margin = new Thickness(0);

        if (availableWidth >= 1100)
        {
            CardsGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            CardsGrid.ColumnDefinitions[1].Width = new GridLength(12);
            CardsGrid.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
            CardsGrid.ColumnDefinitions[3].Width = new GridLength(12);
            CardsGrid.ColumnDefinitions[4].Width = new GridLength(1, GridUnitType.Star);

            PositionCard(CharacterCard, 0, 0);
            PositionCard(ArtistCard, 0, 2);
            PositionCard(AdditionalCard, 0, 4);
        }
        else if (availableWidth >= 760)
        {
            CardsGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            CardsGrid.ColumnDefinitions[1].Width = new GridLength(12);
            CardsGrid.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
            CardsGrid.ColumnDefinitions[3].Width = new GridLength(0);
            CardsGrid.ColumnDefinitions[4].Width = new GridLength(0);

            PositionCard(CharacterCard, 0, 0);
            PositionCard(ArtistCard, 0, 2);
            PositionCard(AdditionalCard, 1, 0);
            Grid.SetColumnSpan(AdditionalCard, 3);
            AdditionalCard.Margin = new Thickness(0, 12, 0, 0);
        }
        else
        {
            CardsGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            for (var index = 1; index < CardsGrid.ColumnDefinitions.Count; index++)
            {
                CardsGrid.ColumnDefinitions[index].Width = new GridLength(0);
            }

            PositionCard(CharacterCard, 0, 0);
            PositionCard(ArtistCard, 1, 0);
            PositionCard(AdditionalCard, 2, 0);
            ArtistCard.Margin = new Thickness(0, 12, 0, 0);
            AdditionalCard.Margin = new Thickness(0, 12, 0, 0);
        }
    }

    private static void PositionCard(FrameworkElement card, int row, int column)
    {
        Grid.SetRow(card, row);
        Grid.SetColumn(card, column);
    }

    private void ModeRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (!_initialized || _syncing ||
            sender is not FrameworkElement element ||
            element.Tag is not string tag)
        {
            return;
        }

        var parts = tag.Split(':', 2);
        if (parts.Length != 2 ||
            !Enum.TryParse<PromptCategory>(parts[0], out var category) ||
            !Enum.TryParse<PromptSelectionMode>(parts[1], out var mode))
        {
            return;
        }

        ViewModel.SetMode(category, mode);
        SyncControls();
    }

    private void RandomCountCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized || _syncing ||
            sender is not ComboBox combo ||
            combo.Tag is not string tag ||
            !Enum.TryParse<PromptCategory>(tag, out var category) ||
            combo.SelectedItem is not int count)
        {
            return;
        }

        ViewModel.SetRandomCount(category, count);
        if (ViewModel.GetMode(category) == PromptSelectionMode.Random) SyncControls();
    }

    private void OpenPicker_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetCategory(sender, out var category) ||
            ViewModel.GetMode(category) != PromptSelectionMode.Fixed)
        {
            return;
        }

        _pickerSearchQueries.TryGetValue(category, out var previousQuery);

        var dialog = new PromptPickerDialog(
            category,
            ViewModel.GetAvailableItems(category),
            ViewModel.GetSelectedItems(category),
            previousQuery ?? string.Empty)
        {
            Owner = Window.GetWindow(this)
        };

        var accepted = dialog.ShowDialog() == true;
        _pickerSearchQueries[category] = dialog.SearchQuery;

        if (!accepted)
        {
            return;
        }

        ViewModel.SetSelectedItems(category, dialog.SelectedItems);
        SyncControls();
    }

    private void SelectionEnabled_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox checkBox ||
            checkBox.DataContext is not PromptItem item)
        {
            return;
        }

        var list = FindVisualAncestor<ListBox>(checkBox);
        if (list is null ||
            !TryGetCategory(list, out var category) ||
            ViewModel.GetMode(category) != PromptSelectionMode.Fixed)
        {
            return;
        }

        ViewModel.SetSelectedItemEnabled(
            category,
            item.Id,
            checkBox.IsChecked == true);
        SyncControls();
    }

    private void SelectedThumbnail_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Image image ||
            image.DataContext is not PromptItem item ||
            string.IsNullOrWhiteSpace(item.ImagePath))
        {
            return;
        }

        new ImagePreviewDialog(item)
        {
            Owner = Window.GetWindow(this)
        }.ShowDialog();

        e.Handled = true;
    }

    private void SelectRandomTags_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetCategory(sender, out var category) ||
            ViewModel.GetMode(category) != PromptSelectionMode.Random)
        {
            return;
        }

        var dialog = new RandomTagPickerDialog(
            category,
            ViewModel.GetAvailableTags(category),
            ViewModel.GetRandomTags(category))
        {
            Owner = Window.GetWindow(this)
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        ViewModel.SetRandomTags(category, dialog.SelectedTags);
        SyncControls();
    }

    private void RemovePromptItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button ||
            button.DataContext is not PromptItem item)
        {
            return;
        }

        var list = FindVisualAncestor<ListBox>(button);
        if (list is null ||
            !TryGetCategory(list, out var category) ||
            ViewModel.GetMode(category) != PromptSelectionMode.Fixed)
        {
            return;
        }

        ViewModel.RemoveSelectedItem(category, item.Id);
        SyncControls();
    }

    private void RemoveSelected_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetCategory(sender, out var category) ||
            ViewModel.GetMode(category) != PromptSelectionMode.Fixed)
        {
            return;
        }

        var list = GetSelectedList(category);
        if (list.SelectedItem is not PromptItem item)
        {
            return;
        }

        ViewModel.RemoveSelectedItem(category, item.Id);
        SyncControls();
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e) =>
        MoveSelection(sender, -1);

    private void MoveDown_Click(object sender, RoutedEventArgs e) =>
        MoveSelection(sender, 1);

    private void MoveSelection(object sender, int offset)
    {
        if (!TryGetCategory(sender, out var category) ||
            ViewModel.GetMode(category) != PromptSelectionMode.Fixed)
        {
            return;
        }

        var list = GetSelectedList(category);
        if (list.SelectedItem is not PromptItem item || list.SelectedIndex < 0)
        {
            return;
        }

        var targetIndex = list.SelectedIndex + offset;
        if (ViewModel.MoveSelectedItem(category, list.SelectedIndex, targetIndex))
        {
            list.SelectedItem = item;
            list.ScrollIntoView(item);
            SyncOutputs();
        }
    }

    private void SelectedList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBox list)
        {
            return;
        }

        _dragStartPoint = e.GetPosition(list);
        _dragSourceList = list;

        var origin = e.OriginalSource as DependencyObject;
        _draggedPrompt =
            FindVisualAncestor<Button>(origin) is null &&
            FindVisualAncestor<CheckBox>(origin) is null
                ? GetPromptFromElement(list, origin)
                : null;
    }

    private void SelectedList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not ListBox list ||
            e.LeftButton != MouseButtonState.Pressed ||
            _dragSourceList != list ||
            _draggedPrompt is null ||
            !TryGetCategory(list, out var category) ||
            ViewModel.GetMode(category) != PromptSelectionMode.Fixed)
        {
            return;
        }

        var current = e.GetPosition(list);
        if (Math.Abs(current.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        DragDrop.DoDragDrop(list, _draggedPrompt, DragDropEffects.Move);
        _draggedPrompt = null;
        _dragSourceList = null;
    }

    private void SelectedList_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = sender is ListBox list &&
                    _dragSourceList == list &&
                    e.Data.GetDataPresent(typeof(PromptItem))
            ? DragDropEffects.Move
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void SelectedList_Drop(object sender, DragEventArgs e)
    {
        if (sender is not ListBox list ||
            _dragSourceList != list ||
            !TryGetCategory(list, out var category) ||
            ViewModel.GetMode(category) != PromptSelectionMode.Fixed ||
            e.Data.GetData(typeof(PromptItem)) is not PromptItem dragged)
        {
            return;
        }

        var fromIndex = list.Items.IndexOf(dragged);
        var target = GetPromptFromElement(list, e.OriginalSource as DependencyObject);
        var toIndex = target is null ? list.Items.Count - 1 : list.Items.IndexOf(target);

        if (fromIndex >= 0 &&
            toIndex >= 0 &&
            ViewModel.MoveSelectedItem(category, fromIndex, toIndex))
        {
            list.SelectedItem = dragged;
            list.ScrollIntoView(dragged);
            SyncOutputs();
        }

        _draggedPrompt = null;
        _dragSourceList = null;
        e.Handled = true;
    }

    private void DirectDraw_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetCategory(sender, out var category)) return;
        ViewModel.RandomizeDirectSelection(category);
        SyncControls();
    }

    private void Recompose_Click(object sender, RoutedEventArgs e) => SyncOutputs();

    private void CopySection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string text } && text.Length > 0)
        {
            Clipboard.SetText(text);
            StatusText.Text = "선택한 구역의 프롬프트를 복사했습니다.";
        }
    }

    private void RandomizeCategory_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetCategory(sender, out var category) ||
            ViewModel.GetMode(category) != PromptSelectionMode.Random)
        {
            return;
        }

        ViewModel.RandomizeCategory(category);
        SyncControls();
    }

    private void RandomizeAll_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.RandomizeAll();
        SyncControls();
    }

    private void CopyPositive_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(PositiveOutput.Text ?? string.Empty);
        StatusText.Text = "Positive 프롬프트를 복사했습니다.";
    }

    private void CopyNegative_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(NegativeOutput.Text ?? string.Empty);
        StatusText.Text = "Negative 프롬프트를 복사했습니다.";
    }

    private async void SaveHistory_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.SaveHistoryAsync(
                PositiveOutput.Text ?? string.Empty,
                NegativeOutput.Text ?? string.Empty, CurrentForge());
            StatusText.Text = "최근 기록에 저장했습니다.";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"최근 기록 저장 실패: {ex.Message}";
        }
    }

    private void SyncControls(bool refreshOutputs = true)
    {
        if (!_initialized)
        {
            return;
        }

        _syncing = true;
        try
        {
            UpdateCategoryControls(
                PromptCategory.Character,
                CharacterDirectRadio,
                CharacterRandomRadio,
                CharacterDisabledRadio,
                CharacterSelectedList,
                CharacterSelectionSummary,
                CharacterEmptySelectionText,
                CharacterDirectControls,
                CharacterRandomControls,
                CharacterRandomCountCombo,
                CharacterDirectCount,
                CharacterDirectDraw,
                CharacterRandomTagsText);

            UpdateCategoryControls(
                PromptCategory.Artist,
                ArtistDirectRadio,
                ArtistRandomRadio,
                ArtistDisabledRadio,
                ArtistSelectedList,
                ArtistSelectionSummary,
                ArtistEmptySelectionText,
                ArtistDirectControls,
                ArtistRandomControls,
                ArtistRandomCountCombo,
                ArtistDirectCount,
                ArtistDirectDraw,
                ArtistRandomTagsText);

            UpdateCategoryControls(
                PromptCategory.Additional,
                AdditionalDirectRadio,
                AdditionalRandomRadio,
                AdditionalDisabledRadio,
                AdditionalSelectedList,
                AdditionalSelectionSummary,
                AdditionalEmptySelectionText,
                AdditionalDirectControls,
                AdditionalRandomControls,
                AdditionalRandomCountCombo,
                AdditionalDirectCount,
                AdditionalDirectDraw,
                AdditionalRandomTagsText);

            if (refreshOutputs) SyncOutputs();
            else
            {
                CopySections.ItemsSource = ViewModel.GetCopySections();
                SyncForge();
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private void UpdateCategoryControls(
        PromptCategory category,
        RadioButton directRadio,
        RadioButton randomRadio,
        RadioButton disabledRadio,
        ListBox selectedList,
        TextBlock summary,
        TextBlock emptyText,
        Panel directControls,
        Panel randomControls,
        ComboBox randomCountCombo,
        ComboBox directCount,
        Button directDraw,
        TextBlock randomTagsText)
    {
        var mode = ViewModel.GetMode(category);
        var selectedItems = ViewModel.GetSelectedItems(category);
        var selectedCount = selectedItems.Count;
        var enabledCount = selectedItems.Count(item => item.IsMixerEnabled);

        foreach (var item in selectedItems)
        {
            item.IsMixerDirectControlEnabled = mode == PromptSelectionMode.Fixed;
        }

        selectedList.Items.Refresh();

        directRadio.IsChecked = mode == PromptSelectionMode.Fixed;
        randomRadio.IsChecked = mode == PromptSelectionMode.Random;
        disabledRadio.IsChecked = mode == PromptSelectionMode.Disabled;

        summary.Text = mode switch
        {
            PromptSelectionMode.Fixed => $"직접 선택 {selectedCount}개 · 활성 {enabledCount}개",
            PromptSelectionMode.Random => $"랜덤 결과 {selectedCount}개",
            _ => "미사용"
        };

        emptyText.Visibility = selectedCount == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        selectedList.IsEnabled = true;
        selectedList.IsHitTestVisible = mode != PromptSelectionMode.Disabled;
        selectedList.Focusable = mode != PromptSelectionMode.Disabled;
        selectedList.Opacity = mode switch
        {
            PromptSelectionMode.Fixed => 1.0,
            PromptSelectionMode.Random => 0.88,
            _ => 0.42
        };

        directControls.IsEnabled = mode == PromptSelectionMode.Fixed;
        directControls.Opacity = mode == PromptSelectionMode.Fixed ? 1.0 : 0.34;

        randomControls.IsEnabled = mode == PromptSelectionMode.Random;
        randomControls.Opacity = mode == PromptSelectionMode.Random ? 1.0 : 0.34;

        summary.Opacity = mode == PromptSelectionMode.Disabled ? 0.55 : 1.0;
        emptyText.Opacity = mode == PromptSelectionMode.Disabled ? 0.45 : 1.0;

        var randomTags = ViewModel.GetRandomTags(category);
        randomTagsText.Text = randomTags.Count == 0
            ? "태그 조건: 전체"
            : $"태그 AND: {string.Join(" + ", randomTags)}";

        var currentCount = ViewModel.GetRandomCount(category);
        directCount.ItemsSource = Enumerable.Range(1, selectedCount).ToArray();
        directCount.SelectedItem = Math.Min(currentCount, selectedCount);
        directCount.IsEnabled = directDraw.IsEnabled = selectedCount > 0;
        var max = Math.Max(
            1,
            Math.Max(ViewModel.GetRandomCandidateCount(category), currentCount));

        randomCountCombo.ItemsSource = Enumerable.Range(1, max).ToArray();
        randomCountCombo.SelectedItem = currentCount;
    }

    private sealed class ForgeRow(ForgeRegion region, string[] choices, int choice, Action changed)
    {
        public ForgeRegion Region { get; } = region;
        public string[] Choices { get; } = choices;
        private int _choice = choice;
        public int Choice
        {
            get => _choice;
            set
            {
                if (value < 0 || value == _choice) return;
                _choice = value;
                changed();
            }
        }
    }

    private ForgeRow[] _forgeRows = [];
    private ForgeSource? _restoredForge;

    private ForgeSource? CurrentForge() => ForgePicker.SelectedItem is ForgeSource source
        ? source with { Links = _forgeRows.Select(row => row.Choice - 1).ToArray(), Output = ForgeOutput.Text }
        : null;

    private void SyncForge(ForgeSource? snapshot = null)
    {
        var previous = ForgePicker.SelectedItem as ForgeSource;
        var sources = ViewModel.GetForgeSources();
        _restoredForge = snapshot;
        if (snapshot is not null)
            sources = [snapshot, .. sources.Where(source => source.Id != snapshot.Id)];
        ForgePanel.Visibility = sources.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ForgePicker.ItemsSource = sources;
        ForgePicker.SelectedItem = snapshot ?? sources.FirstOrDefault(s => s.Id == previous?.Id) ?? sources.FirstOrDefault();
        if (sources.Length == 0) ForgeTable.ItemsSource = _forgeRows = [];
    }

    private void ForgeSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ForgePicker.SelectedItem is not ForgeSource source) return;
        string[] choices = ["연결 없음", "공통", .. ViewModel.ForgeCharacters.Select((item, i) => $"{i + 1} · {item.Title}")];
        _forgeRows = source.Regions.Select((region, i) =>
        {
            var link = source.Links is { } links && i < links.Length ? links[i] : i;
            return new ForgeRow(region, choices, link + 1 < choices.Length ? link + 1 : 0, () => UpdateForgeOutput());
        }).ToArray();
        ForgeTable.ItemsSource = _forgeRows;
        UpdateForgeOutput(source.Output);
    }

    private void UpdateForgeOutput(string? saved = null)
    {
        if (CurrentForge() is not { } source) return;
        var text = saved ?? ViewModel.ComposeForge(source, source.Links!);
        ForgeOutput.Text = text ?? "";
        ForgeCopy.Tag = text;
        ForgeCopy.IsEnabled = !string.IsNullOrEmpty(text);
        ForgeHint.Text = (ReferenceEquals(ForgePicker.SelectedItem, _restoredForge) ? "기록에 저장된 표 · " : "") +
            (ForgePicker.Items.Count > 1 ? "선택한 표만 사용합니다. " : "") +
            (string.IsNullOrEmpty(text) ? "원본 Positive의 줄 수와 빈 줄을 확인하세요." :
                $"영역 {source.Regions.Length}개 · Forge에 왼쪽부터 숫자를 직접 입력하세요.") +
            (!ForgeRegion.CoversCanvas(source.Regions) ? " 가중치가 없는 공간이 있습니다." : "");
    }

    private void SyncOutputs()
    {
        PositiveOutput.Text = ViewModel.PositiveText;
        NegativeOutput.Text = ViewModel.NegativeText;
        CopySections.ItemsSource = ViewModel.GetCopySections();
        RecomposeButton.Visibility = Visibility.Collapsed;
        SyncForge();
    }

    private ListBox GetSelectedList(PromptCategory category) => category switch
    {
        PromptCategory.Character => CharacterSelectedList,
        PromptCategory.Artist => ArtistSelectedList,
        PromptCategory.Additional => AdditionalSelectedList,
        _ => throw new ArgumentOutOfRangeException(nameof(category))
    };

    private static PromptItem? GetPromptFromElement(ListBox list, DependencyObject? element)
    {
        var container = element is null
            ? null
            : ItemsControl.ContainerFromElement(list, element) as ListBoxItem;
        return container?.DataContext as PromptItem;
    }

    private static T? FindVisualAncestor<T>(DependencyObject? element)
        where T : DependencyObject
    {
        while (element is not null)
        {
            if (element is T match)
            {
                return match;
            }

            element = element is FrameworkContentElement contentElement
                ? contentElement.Parent
                : VisualTreeHelper.GetParent(element);
        }

        return null;
    }

    private static bool TryGetCategory(object sender, out PromptCategory category)
    {
        category = default;

        return sender is FrameworkElement element &&
               element.Tag is string tag &&
               Enum.TryParse(tag, out category);
    }
}
