using System.IO;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using DKRandomizeAIImagePromptGenerator.Models;
using DKRandomizeAIImagePromptGenerator.Services;
using Microsoft.Win32;

namespace DKRandomizeAIImagePromptGenerator.Wpf.Views;

public partial class PromptImportDialog : Window
{
    private readonly PromptCategory _category;
    private readonly PromptImportService _importService;
    private readonly List<PromptItem> _importedItems = [];
    private bool _running;

    public PromptImportDialog(
        PromptCategory category,
        PromptImportService importService)
    {
        _category = category;
        _importService = importService;

        InitializeComponent();
        DataContext = this;
        CategoryText.Text = $"대상 분류: {GetCategoryName(category)}";
    }

    public ObservableCollection<PromptImportRow> Rows { get; } = [];

    public IReadOnlyList<PromptItem> ImportedItems => _importedItems;

    private async void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_running)
        {
            return;
        }

        var dialog = new OpenFolderDialog
        {
            Title = "프롬프트 TXT 파일이 있는 폴더 선택",
            Multiselect = false
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        await LoadFilesAsync([], dialog.FolderName, IncludeSubfolders.IsChecked == true);
    }

    private async void ChooseFiles_Click(object sender, RoutedEventArgs e)
    {
        if (_running)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "프롬프트 TXT 파일 선택",
            Filter = "텍스트 파일|*.txt",
            Multiselect = true
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        await LoadFilesAsync(dialog.FileNames);
    }

    internal async Task LoadFilesAsync(IEnumerable<string> files, string? root = null, bool recursive = false)
    {
        _running = true;
        SetSelectionButtonsEnabled(false);
        StartImportButton.IsEnabled = false;
        Rows.Clear();
        _importedItems.Clear();
        ResultSummaryText.Text = string.Empty;
        SelectionSummaryText.Text = "중복 / 유사 여부 검사 중...";

        try
        {
            ConflictModePanel.Visibility = recursive ? Visibility.Collapsed : Visibility.Visible;
            ProjectModeText.Visibility = recursive ? Visibility.Visible : Visibility.Collapsed;
            var plans = root is null
                ? await _importService.PreviewAsync(files, _category)
                : await _importService.PreviewFolderAsync(root, recursive, _category);
            foreach (var plan in plans)
            {
                var row = new PromptImportRow(plan);
                if (plan.Error is not null)
                    row.Status = $"실패 - {ToShortMessage(plan.Error)}";
                else if (plan.Match is { IsExact: true } exact)
                    row.Status = $"제외 - 완전 중복: {exact.Item.Title}";
                else if (plan.Match is { } similar)
                    row.Status = $"주의 - {similar.Similarity:P0} 유사: {similar.Item.Title}";
                Rows.Add(row);
            }

            var exactCount = Rows.Count(row => row.IsExactDuplicate);
            var similarCount = Rows.Count(row => row.IsSimilarMatch);
            SelectionSummaryText.Text =
                $"선택된 파일 {Rows.Count}개 · 완전 중복 {exactCount}개 제외 · 매우 유사 {similarCount}개";
            StartImportButton.IsEnabled = Rows.Any(row => row.CanImport);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SelectionSummaryText.Text = $"폴더 읽기 실패 - {ToShortMessage(ex.Message)}";
        }
        finally
        {
            _running = false;
            SetSelectionButtonsEnabled(true);
        }
    }

    private async void StartImport_Click(object sender, RoutedEventArgs e)
    {
        if (_running || Rows.Count == 0)
        {
            return;
        }

        _running = true;
        SetSelectionButtonsEnabled(false);
        StartImportButton.IsEnabled = false;
        _importedItems.Clear();

        var successCount = 0;
        var excludedCount = Rows.Count(row => row.IsExactDuplicate);
        var failureCount = Rows.Count(row => !row.CanImport && !row.IsExactDuplicate);
        var conflictMode = GetConflictMode();

        foreach (var row in Rows.Where(row => row.CanImport))
        {
            row.Status = "처리 중...";

            try
            {
                var item = await _importService.ImportAsync(
                    row.Plan,
                    _category,
                    conflictMode);
                _importedItems.Add(item);
                row.Status = string.Equals(
                    item.Title,
                    row.Title,
                    StringComparison.Ordinal)
                    ? "완료"
                    : $"완료 - {item.Title}";
                successCount++;
            }
            catch (Exception ex)
            {
                row.Status = $"실패 - {ToShortMessage(ex.Message)}";
                failureCount++;
            }
        }

        ResultSummaryText.Text =
            $"가져오기 완료 · 성공 {successCount}개 / 중복 제외 {excludedCount}개 / 실패 {failureCount}개 / 전체 {Rows.Count}개";

        _running = false;
        SetSelectionButtonsEnabled(true);
    }

    private void SetSelectionButtonsEnabled(bool enabled)
    {
        IncludeSubfolders.IsEnabled = enabled;
        ChooseFolderButton.IsEnabled = enabled;
        ChooseFilesButton.IsEnabled = enabled;
        ConflictModePanel.IsEnabled = enabled;
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (!_running)
        {
            Close();
        }
    }

    private PromptImportConflictMode GetConflictMode()
    {
        if (ForceMergeModeRadioButton.IsChecked == true)
        {
            return PromptImportConflictMode.Overwrite;
        }

        if (RenameModeRadioButton.IsChecked == true)
        {
            return PromptImportConflictMode.Rename;
        }

        return PromptImportConflictMode.Fail;
    }

    private static string GetCategoryName(PromptCategory category) => category switch
    {
        PromptCategory.Artist => "작가 / 스타일",
        PromptCategory.Additional => "추가",
        _ => "캐릭터"
    };

    private static string ToShortMessage(string error)
    {
        var message = error
            .Replace(Environment.NewLine, " ")
            .Trim();

        return message.Length <= 90
            ? message
            : message[..87] + "...";
    }
}

public sealed class PromptImportRow : INotifyPropertyChanged
{
    private string _status = "대기";

    public PromptImportRow(PromptImportPlan plan) => Plan = plan;

    public PromptImportPlan Plan { get; }
    public string Title => Plan.Title;
    public string FileName => Plan.RelativePath;
    public string? Project => Plan.Project;
    public string ImageName => Path.GetFileName(Plan.ImagePath) ?? "없음";
    public bool CanImport => Plan.CanImport;
    public bool IsExactDuplicate => Plan.Match is { IsExact: true };
    public bool IsSimilarMatch => Plan.Match is { IsExact: false };

    public string Status
    {
        get => _status;
        set
        {
            if (_status == value)
            {
                return;
            }

            _status = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
