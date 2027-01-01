using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DKRandomizeAIImagePromptGenerator.Data;
using DKRandomizeAIImagePromptGenerator.Models;
using DKRandomizeAIImagePromptGenerator.ViewModels;
using DKRandomizeAIImagePromptGenerator.Wpf.Services;
using Microsoft.Win32;

namespace DKRandomizeAIImagePromptGenerator.Wpf.Views;

public partial class PromptLibraryView : UserControl
{
    private PromptItem? _editingItem;
    private string? _pendingImageSourcePath;
    private bool _removeImage;
    private bool _loaded;
    private bool _changingCategory;
    private bool _saving;
    private readonly SemaphoreSlim _thumbnailSlots = new(2);
    private (string Title, string Positive, string Negative, string Tags, string Memo, ForgeRegion[] Regions) _originalFields;
    private (string, string, string, string, string, ForgeRegion[]) EditorFields =>
        (TitleBox.Text, PositiveBox.Text, NegativeBox.Text, TagsBox.Text, MemoBox.Text, _regions);
    private bool _suppressSelection;
    private readonly DispatcherTimer _filterDebounceTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(300)
    };

    public PromptLibraryView()
    {
        ViewModel = new PromptLibraryViewModel(((App)Application.Current).Prompts);
        InitializeComponent();
        DataContext = ViewModel;
        WheelScrollService.Enable(EditorScrollViewer);
        _filterDebounceTimer.Tick += FilterDebounceTimer_Tick;
        Loaded += PromptLibraryView_Loaded;
        Unloaded += PromptLibraryView_Unloaded;
        SizeChanged += PromptLibraryView_SizeChanged;
    }

    public PromptLibraryViewModel ViewModel { get; }

    private async void PromptLibraryView_Loaded(object sender, RoutedEventArgs e)
    {
        _loaded = true;
        ApplyResponsiveLayout(ActualWidth);
        SetGalleryMode(true);
        await RefreshAsync();
    }

    private void PromptLibraryView_Unloaded(object sender, RoutedEventArgs e)
    {
        _loaded = false;
        _filterDebounceTimer.Stop();
    }

    private void PromptLibraryView_SizeChanged(object sender, SizeChangedEventArgs e) =>
        ApplyResponsiveLayout(e.NewSize.Width);

    private void ApplyResponsiveLayout(double availableWidth)
    {
        if (availableWidth < 760)
        {
            FilterGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            FilterGrid.ColumnDefinitions[1].Width = new GridLength(0);
            FilterGrid.ColumnDefinitions[2].Width = new GridLength(0);

            Grid.SetRow(SearchFilterPanel, 0);
            Grid.SetColumn(SearchFilterPanel, 0);
            Grid.SetColumnSpan(SearchFilterPanel, 3);

            Grid.SetRow(TagFilterPanel, 1);
            Grid.SetColumn(TagFilterPanel, 0);
            Grid.SetColumnSpan(TagFilterPanel, 3);
            TagFilterPanel.Margin = new Thickness(0, 10, 0, 0);

            ListColumn.MinWidth = 240;
        }
        else
        {
            FilterGrid.ColumnDefinitions[0].Width = new GridLength(2, GridUnitType.Star);
            FilterGrid.ColumnDefinitions[1].Width = new GridLength(12);
            FilterGrid.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);

            Grid.SetRow(SearchFilterPanel, 0);
            Grid.SetColumn(SearchFilterPanel, 0);
            Grid.SetColumnSpan(SearchFilterPanel, 1);

            Grid.SetRow(TagFilterPanel, 0);
            Grid.SetColumn(TagFilterPanel, 2);
            Grid.SetColumnSpan(TagFilterPanel, 1);
            TagFilterPanel.Margin = new Thickness(0);

            ListColumn.MinWidth = 340;
        }

        if (availableWidth < 860)
        {
            Grid.SetRow(CategoryPanel, 0);
            Grid.SetRow(ViewOptionsPanel, 1);
            ViewOptionsPanel.HorizontalAlignment = HorizontalAlignment.Left;
            ViewOptionsPanel.Margin = new Thickness(0, 10, 0, 0);
        }
        else
        {
            Grid.SetRow(CategoryPanel, 0);
            Grid.SetRow(ViewOptionsPanel, 0);
            ViewOptionsPanel.HorizontalAlignment = HorizontalAlignment.Right;
            ViewOptionsPanel.Margin = new Thickness(0);
        }

        if (EditorPane.Visibility == Visibility.Visible)
        {
            EditorColumn.Width = new GridLength(GetEditorWidth(availableWidth));
        }
    }

    private static double GetEditorWidth(double availableWidth) =>
        availableWidth < 820 ? 320 : availableWidth < 1050 ? 350 : 380;

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loaded) return;
        ViewModel.SearchText = SearchBox.Text;
        ViewModel.ResetToFirstPage();
        ScheduleFilterRefresh();
    }

    private void TagFilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loaded) return;
        ViewModel.TagFilter = TagFilterBox.Text;
        ViewModel.ResetToFirstPage();
        ScheduleFilterRefresh();
    }

    private void TagBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Down && e.SystemKey != Key.Down) return;
        var picker = sender == TagFilterBox ? FilterTagPicker : EditorTagPicker;
        picker.Focus();
        picker.IsDropDownOpen = true;
        e.Handled = true;
    }

    private async void TagPicker_Opened(object sender, EventArgs e)
    {
        var picker = (ComboBox)sender;
        var repository = ((App)Application.Current).Prompts;
        var category = ViewModel.SelectedCategory;
        var loading = new[] { new TagUsage("불러오는 중…", 0) };
        picker.ItemsSource = loading;
        try
        {
            var tags = await Task.Run(() => repository.GetTagUsageAsync(category));
            if (picker.ItemsSource != loading || category != ViewModel.SelectedCategory) return;
            picker.ItemsSource = tags.Count > 0 ? tags : new[] { new TagUsage("사용 중인 태그 없음", 0) };
        }
        catch (Exception ex)
        {
            if (picker.ItemsSource != loading) return;
            picker.IsDropDownOpen = false;
            ShowError("태그 불러오기 실패", ex);
        }
    }

    private void TagPicker_Closed(object sender, EventArgs e) =>
        ((ComboBox)sender).ItemsSource = null;

    private void TagPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox { SelectedItem: TagUsage { Count: > 0 } tag } picker) return;
        var box = picker == FilterTagPicker ? TagFilterBox : TagsBox;
        if (box == TagFilterBox)
        {
            box.Text = tag.Name;
        }
        else
        {
            var current = ParseTags(box.Text);
            if (!current.Contains(tag.Name, StringComparer.OrdinalIgnoreCase))
            {
                box.Text = string.Join(", ", current.Append(tag.Name));
            }
        }
        picker.IsDropDownOpen = false;
        box.Focus();
        box.CaretIndex = box.Text.Length;
    }

    private void ScheduleFilterRefresh()
    {
        _filterDebounceTimer.Stop();
        _filterDebounceTimer.Start();
    }

    private async void FilterDebounceTimer_Tick(object? sender, EventArgs e)
    {
        _filterDebounceTimer.Stop();

        if (_loaded)
        {
            await RefreshAsync();
        }
    }

    private async void SortComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded ||
            SortComboBox.SelectedItem is not ComboBoxItem item ||
            item.Tag is not string tag ||
            !Enum.TryParse<PromptLibrarySortOrder>(tag, out var sortOrder))
        {
            return;
        }

        ViewModel.SortOrder = sortOrder;
        ViewModel.ResetToFirstPage();
        _filterDebounceTimer.Stop();
        await RefreshAsync();
    }

    private void TagFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button ||
            button.DataContext is not string tag)
        {
            return;
        }

        TagFilterBox.Text = tag;
        e.Handled = true;
    }

    private async void Category_Checked(object sender, RoutedEventArgs e)
    {
        if (!_loaded || _changingCategory || sender is not RadioButton button || button.Tag is not string tag) return;

        try
        {
            var category = tag switch
            {
                "Artist" => PromptCategory.Artist,
                "Additional" => PromptCategory.Additional,
                _ => PromptCategory.Character
            };

            if (!await ConfirmLeaveEditorAsync())
            {
                _changingCategory = true;
                try
                {
                    var previous = CategoryPanel.Children.OfType<RadioButton>()
                        .First(option => Equals(option.Tag, ViewModel.SelectedCategory.ToString()));
                    previous.IsChecked = true;
                }
                finally { _changingCategory = false; }
                return;
            }
            HideEditor();
            _filterDebounceTimer.Stop();
            await ViewModel.SetCategoryAsync(category);
            UpdateListControls();
        }
        catch (Exception ex)
        {
            ShowError("분류 변경 실패", ex);
        }
    }

    private void GalleryView_Click(object sender, RoutedEventArgs e) => SetGalleryMode(true);
    private void ListView_Click(object sender, RoutedEventArgs e) => SetGalleryMode(false);

    private void SetGalleryMode(bool gallery)
    {
        GalleryListBox.Visibility = gallery ? Visibility.Visible : Visibility.Collapsed;
        DetailListBox.Visibility = gallery ? Visibility.Collapsed : Visibility.Visible;

        GalleryViewButton.ClearValue(Control.BackgroundProperty);
        GalleryViewButton.ClearValue(Control.ForegroundProperty);
        ListViewButton.ClearValue(Control.BackgroundProperty);
        ListViewButton.ClearValue(Control.ForegroundProperty);

        var activeButton = gallery ? GalleryViewButton : ListViewButton;
        activeButton.SetResourceReference(Control.BackgroundProperty, "SelectionBackgroundBrush");
        activeButton.SetResourceReference(Control.ForegroundProperty, "AccentBrush");

        GalleryViewButton.FontWeight = gallery ? FontWeights.SemiBold : FontWeights.Normal;
        ListViewButton.FontWeight = gallery ? FontWeights.Normal : FontWeights.SemiBold;
    }

    private async void PromptList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection || sender is not ListBox list || list.SelectedItem is not PromptItem item) return;
        _suppressSelection = true;
        list.SelectedItem = null;
        _suppressSelection = false;
        if (await ConfirmLeaveEditorAsync()) OpenExisting(item);
    }

    private async void DuplicateCheck_Click(object sender, RoutedEventArgs e)
    {
        if (!await ConfirmLeaveEditorAsync()) return;
        HideEditor();
        try
        {
            var dialog = new PromptDuplicateDialog(ViewModel.SelectedCategory)
            {
                Owner = Window.GetWindow(this)
            };

            dialog.ShowDialog();
            await RefreshAsync();

            if (dialog.DeletedCount > 0)
            {
                StatusText.Text =
                    $"중복 검사에서 {dialog.DeletedCount}개의 프롬프트를 삭제했습니다.";
            }
        }
        catch (Exception ex)
        {
            ShowError("중복 검사 실패", ex);
        }
    }

    private async void ImportPrompts_Click(object sender, RoutedEventArgs e)
    {
        if (!await ConfirmLeaveEditorAsync()) return;
        HideEditor();
        try
        {
            var app = (App)Application.Current;
            var dialog = new PromptImportDialog(
                ViewModel.SelectedCategory,
                app.PromptImport)
            {
                Owner = Window.GetWindow(this)
            };

            dialog.ShowDialog();

            if (dialog.ImportedItems.Count == 0)
            {
                return;
            }

            foreach (var item in dialog.ImportedItems)
            {
                app.MainWindowInstance?.NotifyPromptChanged(item);
            }

            await RefreshAsync();
            StatusText.Text = $"{dialog.ImportedItems.Count}개의 프롬프트를 가져왔습니다.";
        }
        catch (Exception ex)
        {
            ShowError("프롬프트 가져오기 실패", ex);
        }
    }

    private async void NewPrompt_Click(object sender, RoutedEventArgs e)
    {
        if (!await ConfirmLeaveEditorAsync()) return;
        _editingItem = null;
        _pendingImageSourcePath = null;
        _removeImage = false;
        EditorTitleText.Text = "새 프롬프트";
        TitleBox.Text = string.Empty;
        PositiveBox.Text = string.Empty;
        NegativeBox.Text = string.Empty;
        SetRegions([]);
        TagsBox.Text = string.Empty;
        MemoBox.Text = string.Empty;
        TitleValidationText.Visibility = Visibility.Collapsed;
        DuplicateButton.Visibility = Visibility.Collapsed;
        DeleteButton.Visibility = Visibility.Collapsed;
        AddToMixerButton.Visibility = Visibility.Collapsed;
        ClearImagePreview();
        OpenEditorAtTop();
    }

    private void OpenExisting(PromptItem item)
    {
        _editingItem = item;
        _pendingImageSourcePath = null;
        _removeImage = false;
        EditorTitleText.Text = "프롬프트 편집";
        TitleBox.Text = item.Title;
        PositiveBox.Text = item.PositivePrompt;
        NegativeBox.Text = item.NegativePrompt;
        SetRegions(item.ForgeRegions);
        TagsBox.Text = string.Join(", ", item.Tags);
        MemoBox.Text = item.Memo;
        TitleValidationText.Visibility = Visibility.Collapsed;
        DuplicateButton.Visibility = Visibility.Visible;
        DeleteButton.Visibility = Visibility.Visible;
        AddToMixerButton.Visibility = Visibility.Visible;
        ShowStoredImage(item.ImagePath);
        OpenEditorAtTop();
    }

    private ForgeRegion[] _regions = [];

    private void SetRegions(ForgeRegion[] regions)
    {
        _regions = regions;
        ForgeTools.Visibility = ViewModel.SelectedCategory == PromptCategory.Additional
            ? Visibility.Visible : Visibility.Collapsed;
        ForgeEdit.Content = regions.Length == 0 ? "＋ Forge Couple Advanced" : $"Forge Couple Advanced · {regions.Length}개 영역 편집";
    }

    private void EditForge_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ForgeDialog(_regions, PositiveBox.Text) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true && !_regions.SequenceEqual(dialog.Regions)) SetRegions(dialog.Regions);
    }

    private void PasteAll_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var data = ForgeRegion.ParseClipboard(Clipboard.GetText());
            if (MessageBox.Show($"Positive {data.Positive.Split('\n').Length}줄 · Negative {data.Negative.Split('\n').Length}줄 · 영역 {data.Regions.Length}개\n기존 프롬프트와 영역 설정을 모두 교체할까요?",
                    "전체 불러오기", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            PositiveBox.Text = data.Positive;
            NegativeBox.Text = data.Negative;
            SetRegions(data.Regions);
        }
        catch (InvalidDataException ex)
        {
            MessageBox.Show(ex.Message, "전체 불러오기");
        }
    }

    private void OpenEditorAtTop()
    {
        _originalFields = EditorFields;
        EditorColumn.Width = new GridLength(GetEditorWidth(ActualWidth));
        EditorPane.Visibility = Visibility.Visible;
        EditorScrollViewer.ScrollToTop();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(EditorScrollViewer.ScrollToTop));
    }

    internal bool HasPendingEdits => EditorPane.Visibility == Visibility.Visible &&
        (EditorFields != _originalFields || _pendingImageSourcePath is not null ||
         (_removeImage && _editingItem?.ImagePath is not null));

    internal async Task<bool> ConfirmLeaveEditorAsync()
    {
        if (_saving) return false;
        if (!HasPendingEdits) return true;
        var answer = MessageBox.Show(Window.GetWindow(this),
            "변경한 내용을 저장할까요?\n예: 저장   아니요: 변경 버리기   취소: 계속 편집",
            "프롬프트 편집", MessageBoxButton.YesNoCancel, MessageBoxImage.Question,
            MessageBoxResult.Cancel);
        return answer switch
        {
            MessageBoxResult.Yes => await SaveEditorAsync(),
            MessageBoxResult.No => true,
            _ => false
        };
    }

    private async void CancelEdit_Click(object sender, RoutedEventArgs e)
    {
        if (await ConfirmLeaveEditorAsync()) HideEditor();
    }

    private void HideEditor()
    {
        _editingItem = null;
        _pendingImageSourcePath = null;
        _removeImage = false;
        EditorPane.Visibility = Visibility.Collapsed;
        EditorColumn.Width = new GridLength(0);
        TitleValidationText.Visibility = Visibility.Collapsed;
        ClearImagePreview();
    }

    private void ChooseImage_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = "대표 이미지 선택",
                Filter = "이미지 파일|*.png;*.jpg;*.jpeg;*.webp;*.bmp|모든 파일|*.*",
                Multiselect = false
            };
            if (dialog.ShowDialog() != true) return;

            _pendingImageSourcePath = dialog.FileName;
            _removeImage = false;
            ShowImagePreview(dialog.FileName);
        }
        catch (Exception ex)
        {
            ShowError("이미지 선택 실패", ex);
        }
    }

    private void RemoveImage_Click(object sender, RoutedEventArgs e)
    {
        _pendingImageSourcePath = null;
        _removeImage = true;
        ClearImagePreview();
    }

    private async void SavePrompt_Click(object sender, RoutedEventArgs e) =>
        await SaveEditorAsync();

    private async Task<bool> SaveEditorAsync()
    {
        if (_saving) return false;
        if (string.IsNullOrWhiteSpace(TitleBox.Text))
        {
            TitleValidationText.Visibility = Visibility.Visible;
            TitleBox.Focus();
            return false;
        }

        _saving = true;
        IsEnabled = false;
        try
        {
            var app = (App)Application.Current;

            if (_editingItem is null)
            {
                var category = ViewModel.SelectedCategory;
                var positive = PositiveBox.Text;
                var negative = NegativeBox.Text;
                var regions = _regions;
                var duplicateMatch = await Task.Run(async () =>
                {
                    var existingItems = await app.Prompts.SearchAsync(category);
                    return app.PromptDuplicates.FindBestMatch(
                        positive, negative, existingItems, regions: regions);
                });

                if (duplicateMatch is { IsExact: true })
                {
                    MessageBox.Show(
                        $"같은 내용의 프롬프트가 이미 있습니다.\n\n기존 프롬프트: {duplicateMatch.Item.Title}",
                        "완전 중복 프롬프트",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return false;
                }

                if (duplicateMatch is not null &&
                    MessageBox.Show(
                        $"'{duplicateMatch.Item.Title}' 프롬프트와 {duplicateMatch.Similarity:P0} 유사합니다.\n그래도 저장하시겠습니까?",
                        "유사 프롬프트 확인",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning) != MessageBoxResult.Yes)
                {
                    return false;
                }
            }

            var previousImagePath = _editingItem?.ImagePath;
            var imagePath = previousImagePath;

            if (_pendingImageSourcePath is not null)
            {
                imagePath = await app.Images.ImportAsync(_pendingImageSourcePath);
            }
            else if (_removeImage)
            {
                imagePath = null;
            }

            var tags = ParseTags(TagsBox.Text);
            PromptItem savedItem;

            if (_editingItem is null)
            {
                savedItem = await ViewModel.CreateAsync(
                    TitleBox.Text,
                    PositiveBox.Text,
                    NegativeBox.Text,
                    MemoBox.Text,
                    imagePath,
                    tags, _regions);
            }
            else
            {
                await ViewModel.UpdateAsync(
                    _editingItem,
                    TitleBox.Text,
                    PositiveBox.Text,
                    NegativeBox.Text,
                    MemoBox.Text,
                    imagePath,
                    tags, _regions);
                savedItem = _editingItem;
            }

            app.MainWindowInstance?.NotifyPromptChanged(savedItem);

            if (previousImagePath is not null && previousImagePath != imagePath)
            {
                await app.Images.DeleteIfUnreferencedAsync(previousImagePath);
            }

            StatusText.Text = "프롬프트를 저장했습니다.";
            HideEditor();
            UpdateListControls();
            return true;
        }
        catch (Exception ex)
        {
            ShowError("프롬프트 저장 실패", ex);
            return false;
        }
        finally
        {
            IsEnabled = true;
            _saving = false;
        }
    }

    private void AddToMixer_Click(object sender, RoutedEventArgs e)
    {
        if (_editingItem is not null)
        {
            AddItemToMixer(_editingItem);
        }
    }

    private void AddGalleryItemToMixer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button &&
            button.DataContext is PromptItem item)
        {
            AddItemToMixer(item);
        }
    }

    private void AddItemToMixer(PromptItem item)
    {
        var app = (App)Application.Current;
        var window = Window.GetWindow(this) as MainWindow ?? app.MainWindowInstance;
        if (window is null)
        {
            StatusText.Text = "조합 화면에 연결할 수 없습니다.";
            return;
        }

        var added = window.AddPromptToMixer(item);
        StatusText.Text = added
            ? $"'{item.Title}'을(를) 조합에 추가했습니다."
            : $"'{item.Title}'은(는) 이미 조합에 추가되어 있습니다.";
    }

    private async void DuplicatePrompt_Click(object sender, RoutedEventArgs e)
    {
        if (_editingItem is not { } source || !await ConfirmLeaveEditorAsync()) return;

        _saving = true;
        IsEnabled = false;
        try
        {
            var copy = await ViewModel.DuplicateAsync(source);
            ((App)Application.Current).MainWindowInstance?.NotifyPromptChanged(copy);
            UpdateListControls();
            StatusText.Text = "프롬프트를 복제했습니다.";
            OpenExisting(copy);
        }
        catch (Exception ex)
        {
            ShowError("프롬프트 복제 실패", ex);
        }
        finally
        {
            IsEnabled = true;
            _saving = false;
        }
    }

    private async void DeletePrompt_Click(object sender, RoutedEventArgs e)
    {
        if (_editingItem is null) return;
        var item = _editingItem;

        if (MessageBox.Show(
                $"'{item.Title}' 프롬프트를 삭제합니다.\n최근 기록의 최종 텍스트는 유지됩니다.",
                "프롬프트 삭제",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        _saving = true;
        IsEnabled = false;
        try
        {
            var app = (App)Application.Current;
            await ViewModel.DeleteAsync(item);
            await app.Images.DeleteIfUnreferencedAsync(item.ImagePath);
            app.MainWindowInstance?.NotifyPromptDeleted(item);
            StatusText.Text = "프롬프트를 삭제했습니다.";
            HideEditor();
            UpdateListControls();
        }
        catch (Exception ex)
        {
            ShowError("프롬프트 삭제 실패", ex);
        }
        finally
        {
            IsEnabled = true;
            _saving = false;
        }
    }

    private async Task RefreshAsync()
    {
        try
        {
            await ViewModel.RefreshAsync();
            UpdateListControls();
        }
        catch (Exception ex)
        {
            ShowError("프롬프트 불러오기 실패", ex);
        }
    }

    private async Task ChangePageAsync(int pageIndex)
    {
        try
        {
            await ViewModel.GoToPageAsync(pageIndex);
            UpdateListControls();
        }
        catch (Exception ex)
        {
            ShowError("페이지 이동 실패", ex);
        }
    }

    private async void PreviousPage_Click(object sender, RoutedEventArgs e) =>
        await ChangePageAsync(ViewModel.CurrentPageIndex - 1);

    private async void NextPage_Click(object sender, RoutedEventArgs e) =>
        await ChangePageAsync(ViewModel.CurrentPageIndex + 1);

    private async void PageNumber_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is int pageIndex)
        {
            await ChangePageAsync(pageIndex);
        }
    }

    private void UpdatePagingControls()
    {
        var totalCount = ViewModel.TotalCount;
        var totalPages = ViewModel.TotalPages;
        var currentPageIndex = ViewModel.CurrentPageIndex;

        PreviousPageButton.IsEnabled = ViewModel.HasPreviousPage;
        NextPageButton.IsEnabled = ViewModel.HasNextPage;
        PageNumberPanel.Children.Clear();

        if (totalCount == 0)
        {
            PageRangeText.Text = "0개";
            return;
        }

        var firstItem = currentPageIndex * PromptLibraryViewModel.PageSize + 1;
        var lastItem = Math.Min(
            totalCount,
            firstItem + ViewModel.Items.Count - 1);
        PageRangeText.Text = $"{firstItem}-{lastItem} / 전체 {totalCount}개";

        var visiblePageCount = Math.Min(5, totalPages);
        var firstPageIndex = Math.Clamp(
            currentPageIndex - visiblePageCount / 2,
            0,
            Math.Max(0, totalPages - visiblePageCount));
        var lastPageIndex = firstPageIndex + visiblePageCount;

        for (var pageIndex = firstPageIndex;
             pageIndex < lastPageIndex;
             pageIndex++)
        {
            var button = new Button
            {
                Content = (pageIndex + 1).ToString(),
                Tag = pageIndex,
                MinWidth = 32,
                Padding = new Thickness(7, 5, 7, 5),
                Margin = new Thickness(0, 0, 6, 0),
                IsEnabled = pageIndex != currentPageIndex
            };
            button.Click += PageNumber_Click;
            PageNumberPanel.Children.Add(button);
        }
    }

    private void UpdateListControls()
    {
        UpdatePagingControls();
        UpdateEmptyState();
    }

    private void UpdateEmptyState() =>
        EmptyState.Visibility = ViewModel.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void ShowStoredImage(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            ClearImagePreview();
            return;
        }

        try
        {
            ShowImagePreview(((App)Application.Current).Images.ResolvePath(relativePath));
        }
        catch
        {
            ClearImagePreview();
        }
    }

    private void Thumbnail_Loaded(object sender, RoutedEventArgs e) =>
        LoadThumbnail((Image)sender);

    private void Thumbnail_Changed(object sender, DependencyPropertyChangedEventArgs e)
    {
        var image = (Image)sender;
        if (e.Property == DataContextProperty) image.Source = null;
        if (image.IsLoaded) LoadThumbnail(image);
    }

    private async void LoadThumbnail(Image image)
    {
        if (!image.IsVisible || image.Source is not null ||
            image.DataContext is not PromptItem item || string.IsNullOrWhiteSpace(item.ImagePath)) return;

        var images = ((App)Application.Current).Images;
        var path = item.ImagePath;
        await _thumbnailSlots.WaitAsync();
        try
        {
            if (!image.IsVisible || image.DataContext != item || image.Source is not null) return;
            var bitmap = await Task.Run(() => DecodeImage(images.ResolvePath(path), 300));
            if (image.DataContext == item && item.ImagePath == path) image.Source = bitmap;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                                   or ArgumentException or FormatException or System.Runtime.InteropServices.COMException)
        {
            // A missing or unreadable thumbnail leaves the card usable.
        }
        finally
        {
            _thumbnailSlots.Release();
        }
    }

    private static BitmapImage DecodeImage(string path, int width)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = width;
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private void ShowImagePreview(string path)
    {
        EditorImagePreview.Source = DecodeImage(path, 640);
        EditorImagePreview.Visibility = Visibility.Visible;
        EditorImagePlaceholder.Visibility = Visibility.Collapsed;
        RemoveImageButton.IsEnabled = true;
    }

    private void ClearImagePreview()
    {
        EditorImagePreview.Source = null;
        EditorImagePreview.Visibility = Visibility.Collapsed;
        EditorImagePlaceholder.Visibility = Visibility.Visible;
        RemoveImageButton.IsEnabled = false;
    }

    private void ShowError(string title, Exception ex)
    {
        StatusText.Text = $"{title}: {ex.Message}";
        MessageBox.Show(ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private static IReadOnlyList<string> ParseTags(string value) =>
        value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
