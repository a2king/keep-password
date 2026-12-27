using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;

namespace KeepPassword.App.Views;

public partial class LogoPickerWindow : Window
{
    private readonly IImage? _automatic;
    private readonly string _badge = "";
    private string _value = "";
    private static readonly string[] Colors = ["#2261DA", "#087B66", "#BC432C", "#7644C8", "#46556F"];

    public LogoPickerWindow()
    {
        InitializeComponent();
        Category.ItemsSource = new[] { "全部分类", "常用", "开发", "数据", "运维", "更多" };
        Category.SelectedIndex = 0;
        Palette.ItemsSource = new[] { "蓝色", "绿色", "红色", "紫色", "灰色" };
        Palette.SelectedIndex = 0;
        Category.SelectionChanged += (_, _) => Filter();
        Query.TextChanged += (_, _) => Filter();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    internal LogoPickerWindow(string value, IImage? automatic, string badge) : this()
    {
        _automatic = automatic;
        _badge = badge;
        _value = value;
        Filter();
        SelectIcon(value);
    }

    private void Filter()
    {
        var query = Query.Text?.Trim() ?? "";
        Tiles.Children.Clear();
        foreach (var item in LogoCatalog.All)
        {
            if (Category.SelectedIndex > 0 && item.Category != Category.SelectedItem as string) continue;
            if (!string.IsNullOrEmpty(query) && !(item.Name + " " + item.Id + " " + item.Aliases)
                .Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            var button = new Button
            {
                Classes = { "tile" }, Tag = item.Id,
                Content = new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(12),
                            Background = Brushes.WhiteSmoke, HorizontalAlignment = HorizontalAlignment.Center,
                            Child = new Image { Width = 26, Height = 26, Source = item.Image } },
                        new TextBlock { Text = item.Name, FontSize = 11.5, MaxWidth = 84,
                            TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center }
                    }
                }
            };
            ToolTip.SetTip(button, item.Name);
            button.Classes.Set("selected", item.Id == _value);
            button.Click += (_, _) => SelectIcon(item.Id);
            Tiles.Children.Add(button);
        }
        Empty.IsVisible = Tiles.Children.Count == 0;
        CountLabel.Text = $"{Tiles.Children.Count} 个图标";
        Gallery.Offset = default;
    }

    private void SelectIcon(string value)
    {
        _value = value;
        Preview.Source = LogoCatalog.Resolve(value) ?? _automatic;
        Letters.Text = Preview.Source == null ? _badge : "";
        Caption.Text = value.Length == 0 ? "自动匹配" :
            LogoCatalog.All.FirstOrDefault(item => item.Id == value)?.Name ?? "自定义图标";
        Hint.Text = "应用后请在详情中保存修改";
        foreach (var button in Tiles.Children.OfType<Button>()) button.Classes.Set("selected", value == button.Tag as string);
    }

    private void OnLetters(object? sender, RoutedEventArgs e)
    {
        var text = Monogram.Text?.Trim();
        if (string.IsNullOrEmpty(text) || text.Any(char.IsControl)) { Hint.Text = "请先输入文字"; return; }
        var tile = new Border
        {
            Background = Brush.Parse(Colors[Palette.SelectedIndex]), CornerRadius = new CornerRadius(32),
            Child = new TextBlock { Text = text, FontSize = text.Length == 1 ? 76 : 53, FontWeight = FontWeight.Bold,
                Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center }
        };
        tile.Measure(new Size(128, 128));
        tile.Arrange(new Rect(0, 0, 128, 128));
        using var bitmap = new RenderTargetBitmap(new PixelSize(128, 128));
        bitmap.Render(tile);
        using var output = new MemoryStream();
        bitmap.Save(output);
        SelectIcon(LogoCatalog.Normalize(output.ToArray()));
    }

    private async void OnUpload(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择图标", AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("图片") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp"] }]
            });
            if (!IsVisible || files.Count == 0) return;
            using var file = files[0];
            await using var input = await file.OpenReadAsync();
            var bytes = new byte[5 * 1024 * 1024 + 1];
            var length = await input.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false);
            var normalized = await Task.Run(() => LogoCatalog.Normalize(bytes[..length]));
            if (IsVisible) SelectIcon(normalized);
        }
        catch (InvalidDataException ex) { Hint.Text = ex.Message; }
        catch (Exception) { Hint.Text = "无法读取图片，请换一张重试。"; }
    }

    private void OnReset(object? sender, RoutedEventArgs e) => SelectIcon("");
    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
    private void OnApply(object? sender, RoutedEventArgs e) => Close(_value);
}
