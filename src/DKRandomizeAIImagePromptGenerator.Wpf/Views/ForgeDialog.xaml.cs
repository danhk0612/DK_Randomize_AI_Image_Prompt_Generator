using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using DKRandomizeAIImagePromptGenerator.Models;

namespace DKRandomizeAIImagePromptGenerator.Wpf.Views;

public partial class ForgeDialog : Window
{
    private readonly ObservableCollection<Row> _rows = [];
    private readonly string[] _lines;
    public ForgeRegion[] Regions { get; private set; } = [];

    public ForgeDialog(ForgeRegion[] regions, string positive)
    {
        _lines = positive.Trim().ReplaceLineEndings("\n").Split('\n');
        InitializeComponent();
        Table.ItemsSource = _rows;
        Table.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, _) =>
            Dispatcher.InvokeAsync(RefreshPreview)));
        LoadRows(regions);
    }

    private sealed class Row(ForgeRegion region)
    {
        private static string Format(decimal n) => n.ToString("0.00##########################", CultureInfo.InvariantCulture);
        public string Name { get; set; } = region.Name;
        public string X1 { get; set; } = Format(region.X1);
        public string X2 { get; set; } = Format(region.X2);
        public string Y1 { get; set; } = Format(region.Y1);
        public string Y2 { get; set; } = Format(region.Y2);
        public string W { get; set; } = Format(region.W);
        public ForgeRegion ToRegion(int index) =>
            ForgeRegion.FromCells([Name.Trim(), X1.Trim(), X2.Trim(), Y1.Trim(), Y2.Trim(), W.Trim()], index);
    }

    private void LoadRows(ForgeRegion[] regions)
    {
        _rows.Clear();
        foreach (var region in regions) _rows.Add(new Row(region));
        Table.SelectedIndex = 0;
        RefreshPreview();
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        _rows.Add(new Row(new(_rows.Count == 0 ? "공통" : $"영역 {_rows.Count + 1}", 0, 1, 0, 1, 1)));
        Table.SelectedIndex = _rows.Count - 1;
        Table.ScrollIntoView(Table.SelectedItem);
        RefreshPreview();
    }

    private void Move_Click(object sender, RoutedEventArgs e)
    {
        int from = Table.SelectedIndex;
        int to = from + int.Parse((string)((Button)sender).Tag);
        if (from < 0 || to < 0 || to >= _rows.Count) return;
        _rows.Move(from, to);
        Table.SelectedIndex = to;
        RefreshPreview();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (Table.SelectedIndex >= 0) _rows.RemoveAt(Table.SelectedIndex);
        RefreshPreview();
    }

    private void Clear_Click(object sender, RoutedEventArgs e) => LoadRows([]);

    private void Paste_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var rows = ForgeRegion.Parse(Clipboard.GetText());
            if (rows.Length == 0) throw new InvalidDataException("영역 표를 복사하세요.");
            LoadRows(rows);
        }
        catch (InvalidDataException ex) { MessageBox.Show(this, ex.Message, "표 붙여넣기"); }
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshPreview();

    private void RefreshPreview()
    {
        Preview.Children.Clear();
        var selected = Table.SelectedIndex;
        LineTitle.Text = selected < 0 ? "영역을 추가하거나 표를 붙여넣으세요." : $"Positive · {selected + 1}번째 줄";
        LineText.Text = _lines.ElementAtOrDefault(selected) ?? "";
        try
        {
            Regions = _rows.Select((row, i) => row.ToRegion(i)).ToArray();
            ApplyButton.IsEnabled = true;
        }
        catch (InvalidDataException ex)
        {
            ApplyButton.IsEnabled = false;
            Status.Text = ex.Message;
            return;
        }

        Status.Text = Regions.Length == 0 ? "영역 설정 없음" :
            $"Positive {_lines.Length}줄 / 영역 {Regions.Length}개" +
            (_lines.Length != Regions.Length ? " · 줄 수 불일치" : "") +
            (!ForgeRegion.CoversCanvas(Regions) ? " · 가중치가 없는 공간이 있습니다." : "");
        Brush[] colors = [Brushes.SlateGray, Brushes.RoyalBlue, Brushes.DarkOrange, Brushes.SeaGreen, Brushes.Orchid];
        foreach (int i in Enumerable.Range(0, Regions.Length).OrderBy(i => i == selected))
        {
            var r = Regions[i];
            var brush = colors[i % colors.Length];
            var box = new Rectangle
            {
                Width = (double)(r.X2 - r.X1) * Preview.Width, Height = (double)(r.Y2 - r.Y1) * Preview.Height,
                Fill = brush, Opacity = selected == i ? 0.55 : 0.17,
                Stroke = Brushes.Black, StrokeThickness = selected == i ? 4 : 1, ToolTip = $"{r.Name} · {r.W}"
            };
            Canvas.SetLeft(box, (double)r.X1 * Preview.Width);
            Canvas.SetTop(box, (double)r.Y1 * Preview.Height);
            Preview.Children.Add(box);
        }
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        Table.CommitEdit();
        RefreshPreview();
        if (ApplyButton.IsEnabled) DialogResult = true;
    }
}
