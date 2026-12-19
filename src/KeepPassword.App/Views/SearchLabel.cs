using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace KeepPassword.App.Views;

public sealed class SearchLabel : TextBlock
{
    public static readonly StyledProperty<string> CaptionProperty = AvaloniaProperty.Register<SearchLabel, string>(nameof(Caption), "");
    public static readonly StyledProperty<string> QueryProperty = AvaloniaProperty.Register<SearchLabel, string>(nameof(Query), "");
    public string Caption { get => GetValue(CaptionProperty); set => SetValue(CaptionProperty, value); }
    public string Query { get => GetValue(QueryProperty); set => SetValue(QueryProperty, value); }
    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != CaptionProperty && change.Property != QueryProperty) return;
        var caption = Caption ?? "";
        var terms = (Query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var parts = new InlineCollection();
        int start = 0;
        while (start < caption.Length)
        {
            int next = caption.Length, length = 0;
            foreach (var term in terms)
            {
                int i = caption.IndexOf(term, start, StringComparison.OrdinalIgnoreCase);
                if (i >= 0 && (i < next || (i == next && term.Length > length))) (next, length) = (i, term.Length);
            }
            if (next > start) parts.Add(new Run(caption[start..next]));
            if (length > 0) parts.Add(new Run(caption.Substring(next, length))
                { FontWeight = FontWeight.Bold, Foreground = Brush.Parse("#397FEA") });
            start = next + length;
        }
        Inlines = parts;
    }
}
