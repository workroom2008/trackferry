using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using TrackFerry.CoreBridge.Voice;
using TrackFerry.Desktop.Services;
using Windows.UI;

namespace TrackFerry.Desktop.Controls;

/// <summary>传声面板和推送设置共用的小块：图标、可勾选的卡片、成组的行。</summary>
internal static class VoiceParts
{
    public const string One = "M8.5 3.5h7a2 2 0 0 1 2 2v13a2 2 0 0 1-2 2h-7a2 2 0 0 1-2-2v-13a2 2 0 0 1 2-2z M12 11a2.9 2.9 0 1 1 0 5.8 2.9 2.9 0 0 1 0-5.8z M12 7.2h.01";
    public const string Two = "M4 5h6.5v14H4z M13.5 5H20v14h-6.5z M7.25 12.2a1.6 1.6 0 1 1 0 3.2 1.6 1.6 0 0 1 0-3.2z M16.75 12.2a1.6 1.6 0 1 1 0 3.2 1.6 1.6 0 0 1 0-3.2z M7.25 8.4h.01 M16.75 8.4h.01";
    public const string Loud = "M4 9.5v5h3.5L12 18.5v-13L7.5 9.5z M15.5 9a4.2 4.2 0 0 1 0 6 M18 6.5a7.8 7.8 0 0 1 0 11";
    public const string Bell = "M6 16.5V11a6 6 0 0 1 12 0v5.5l1.5 1.5h-15z M10 20.5h4";
    public const string SoundIn = "M12.5 4.5h6a2 2 0 0 1 2 2v11a2 2 0 0 1-2 2h-6 M3.5 10.5v3 M6.8 8v8 M10.1 10v4 M13.4 11.2v1.6 M17 8.2h.01";
    private const string Check = "M6 12.6l4 4L18 8.4";

    public static Brush Res(string key) => (Brush)Application.Current.Resources[key];
    public static Style Named(string key) => (Style)Application.Current.Resources[key];

    public static Brush Ink(double alpha)
    {
        var c = AppServices.Instance.ThemeManager.CurrentPalette.Ink;
        return new SolidColorBrush(Color.FromArgb((byte)(alpha * 255), c.R, c.G, c.B));
    }

    public static TextBlock Text(string text, double size = 14, string brush = "TfInkBrush", bool bold = false) => new()
    {
        Text = text, FontSize = size, Foreground = Res(brush), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
    };

    public static TextBlock Says(string text)
    {
        var t = Text(text, 12.5, "TfInk2Brush");
        t.TextWrapping = TextWrapping.Wrap;
        t.Margin = new Thickness(4, 0, 4, 0);
        return t;
    }

    public static FrameworkElement Icon(string data, double size, Brush brush, double stroke = 1.6)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), data), Stroke = brush, StrokeThickness = stroke,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        });
        return new Viewbox { Width = size, Height = size, Child = canvas };
    }

    private static Border Tick(bool on) => new()
    {
        Width = 20, Height = 20, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(on ? 0 : 1.5), BorderBrush = Ink(.28),
        Background = on ? Res("TfInkBrush") : null, Child = on ? Icon(Check, 15, Res("TfBgBrush"), 2.2) : null,
    };

    /// <summary>重建一块内容后，把键盘焦点还给同名的那个按钮，免得每按一次就跳走。</summary>
    public static void KeepFocus(Panel panel, Action rebuild)
    {
        var had = panel.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as Button : null;
        var name = had is { Tag: string tag, FocusState: FocusState.Keyboard } && Within(had, panel) ? tag : null;
        rebuild();
        if (name is not null) panel.DispatcherQueue.TryEnqueue(() => Find(panel, name)?.Focus(FocusState.Keyboard));
    }

    private static bool Within(DependencyObject? e, DependencyObject panel)
    {
        for (; e is not null; e = VisualTreeHelper.GetParent(e))
            if (e == panel) return true;
        return false;
    }

    private static Button? Find(DependencyObject at, string name)
    {
        if (at is Button { Tag: string tag } b && tag == name) return b;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(at); i++)
            if (Find(VisualTreeHelper.GetChild(at, i), name) is { } found) return found;
        return null;
    }

    public static T At<T>(T e, int row, int column, int rowSpan = 1, int columnSpan = 1) where T : FrameworkElement
    {
        Grid.SetRow(e, row);
        Grid.SetColumn(e, column);
        Grid.SetRowSpan(e, rowSpan);
        Grid.SetColumnSpan(e, columnSpan);
        return e;
    }

    /// <summary>可勾选的卡片。block 是图标在上、名字在下的方块，否则是一行。</summary>
    public static Button Tile(string mark, string title, string note, Brush noteBrush, bool on, bool block, bool tick, Action onClick)
    {
        var dark = AppServices.Instance.ThemeManager.CurrentPalette.IsDark;
        var ink = Res(on ? "TfInkBrush" : "TfInk2Brush");
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = Text(title, 14, bold: true);
        name.Foreground = ink;
        var says = Text(note, 12.5);
        says.Foreground = noteBrush;
        var words = new StackPanel { Children = { name, says }, VerticalAlignment = block ? VerticalAlignment.Bottom : VerticalAlignment.Center };
        var icon = Icon(mark, 22, ink);
        if (block)
        {
            name.TextWrapping = TextWrapping.Wrap;
            name.MaxLines = 2;
            grid.RowDefinitions.Add(new RowDefinition());
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            icon.VerticalAlignment = VerticalAlignment.Top;
            icon.HorizontalAlignment = HorizontalAlignment.Left;
            grid.Children.Add(At(icon, 0, 0));
            grid.Children.Add(At(words, 1, 0, 1, 3));
        }
        else
        {
            grid.Children.Add(At(icon, 0, 0));
            grid.Children.Add(At(words, 0, 1));
        }
        if (tick)
        {
            var mark2 = Tick(on);
            mark2.VerticalAlignment = block ? VerticalAlignment.Top : VerticalAlignment.Center;
            grid.Children.Add(At(mark2, 0, 2));
        }
        var button = new Button
        {
            Content = grid, Tag = title, Style = Named("TfButtonStyle"), HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
            MinHeight = block ? 104 : 58, Padding = block ? new Thickness(14, 13, 14, 11) : new Thickness(13, 8, 13, 8), CornerRadius = new CornerRadius(18),
            Background = !on ? Ink(.055) : dark ? Ink(.15) : new SolidColorBrush(Color.FromArgb(189, 255, 255, 255)),
            BorderBrush = on ? Ink(dark ? .16 : .06) : new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)), BorderThickness = new Thickness(1),
        };
        AutomationProperties.SetName(button, $"{title}，{note}");
        AutomationProperties.SetItemStatus(button, on ? "已选" : "未选");
        button.Click += (_, _) => onClick();
        return button;
    }

    /// <summary>可勾选的音箱：一台或很多台时排成行，几台时是一块一块的。</summary>
    public static FrameworkElement Speakers(IReadOnlyList<AnnounceSpeaker> speakers, Func<AnnounceSpeaker, bool> has, Func<AnnounceSpeaker, (string Text, string Brush)> note, Action<AnnounceSpeaker> flip)
    {
        var many = speakers.Count > 6;
        var across = speakers.Count switch { 1 => 1, 3 or 5 or 6 => 3, _ => 2 };
        var grid = new Grid { RowSpacing = 10, ColumnSpacing = 10 };
        for (var i = 0; i < across; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < speakers.Count; i++)
        {
            if (i % across == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var s = speakers[i];
            var (text, brush) = note(s);
            grid.Children.Add(At(Tile(s.Stereo ? Two : One, s.Name, text, Res(brush), has(s), !many && speakers.Count > 1, speakers.Count > 1, () => flip(s)), i / across, i % across));
        }
        return many ? new ScrollViewer { MaxHeight = 246, Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } : grid;
    }

    /// <summary>圆角底的一组。</summary>
    public static Border Group(UIElement content, Thickness padding = default) => new() { CornerRadius = new CornerRadius(18), Background = Ink(.055), Padding = padding, Child = content };

    public static Border Hair() => new() { Height = 1, Background = Ink(.07) };

    public static Button Act(string label, Action onClick, bool main = false, bool bad = false)
    {
        var b = new Button
        {
            Content = label, Tag = label, Style = Named(main ? "TfPrimaryButtonStyle" : "TfButtonStyle"), MinWidth = 62, MinHeight = 36, Padding = new Thickness(14, 5, 14, 6),
            CornerRadius = new CornerRadius(18), VerticalAlignment = VerticalAlignment.Center, FontSize = 13,
        };
        if (bad) b.Foreground = Res("TfBadBrush");
        b.Click += (_, _) => onClick();
        return b;
    }

    public static Grid Row(FrameworkElement left, params UIElement[] right)
    {
        var g = new Grid { ColumnSpacing = 10, MinHeight = 54, Padding = new Thickness(16, 7, 8, 7) };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        left.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(left);
        var acts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        foreach (var r in right) acts.Children.Add(r);
        g.Children.Add(At(acts, 0, 1));
        return g;
    }

    public static Grid Head(string title, FrameworkElement? right = null)
    {
        var g = new Grid { Margin = new Thickness(4, 0, 4, 0), MinHeight = 28, ColumnSpacing = 10 };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(Text(title, 14, bold: true));
        if (right is not null) g.Children.Add(At(right, 0, 1));
        return g;
    }
}
