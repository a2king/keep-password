using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using KeepPassword.App.Views;

namespace KeepPassword.App.Tests;

public class SearchInputTests
{
    [AvaloniaFact]
    public void MainSearch_ShowsPreeditWithoutUnderlineAndAcceptsChinese()
    {
        var window = new MainWindow { AllowClose = true };
        try
        {
            window.FindControl<Control>("VaultRoot")!.IsVisible = true;
            window.Show();
            var search = window.FindControl<TextBox>("SearchBox")!;
            Assert.True(search.Focus());
            Assert.True(InputMethod.GetIsInputMethodEnabled(search));

            var presenter = search.GetVisualDescendants().OfType<TextPresenter>().Single();
            var watermark = search.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "PART_Watermark");
            Assert.True(watermark.IsVisible);
            presenter.PreeditText = "zhong'wen";

            Assert.False(watermark.IsVisible);
            var runs = presenter.TextLayout.TextLines.SelectMany(line => line.TextRuns).OfType<ShapedTextRun>().ToArray();
            Assert.Equal("zhong'wen", string.Concat(runs.Select(run => run.Text.ToString())));
            Assert.All(runs, run => Assert.Null(run.Properties.TextDecorations));

            presenter.PreeditText = null;
            window.KeyTextInput("中文");
            Assert.Equal("中文", search.Text);
        }
        finally { window.Close(); }
    }
}
