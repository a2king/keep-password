using Avalonia;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace KeepPassword.App.Controls;

public sealed class SearchTextPresenter : TextPresenter
{
    private Size _layoutConstraint;

    protected override Size MeasureOverride(Size availableSize)
    {
        _layoutConstraint = availableSize;
        return base.MeasureOverride(availableSize);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = base.ArrangeOverride(finalSize);
        if (_layoutConstraint.Width != finalSize.Width)
            _layoutConstraint = new Size(Math.Ceiling(finalSize.Width), double.PositiveInfinity);
        return size;
    }

    protected override TextLayout CreateTextLayout()
    {
        if (PreeditText is not { Length: > 0 } preedit)
            return base.CreateTextLayout();

        // 仅改拼音组合期间的显示，输入法仍管理候选词、光标和文字提交。
        var text = (Text ?? string.Empty).Insert(CaretIndex, preedit);
        return new TextLayout(text, new Typeface(FontFamily, FontStyle, FontWeight, FontStretch),
            FontFeatures, FontSize, Foreground, TextAlignment, TextWrapping,
            maxWidth: _layoutConstraint.Width == 0 ? double.PositiveInfinity : _layoutConstraint.Width,
            maxHeight: _layoutConstraint.Height == 0 ? double.PositiveInfinity : _layoutConstraint.Height,
            flowDirection: FlowDirection, lineHeight: LineHeight, letterSpacing: LetterSpacing);
    }
}
