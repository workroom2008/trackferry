using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using TrackFerry.Desktop.Design;
using TrackFerry.Desktop.Services;

namespace TrackFerry.Desktop.Controls;

/// <summary>
/// 弹窗跟随 TrackFerry 自己的深浅色。ContentDialog 开在弹出层里，不继承窗口根元素的主题，
/// 不设的话会跟系统走：系统深色、应用浅色时就成了浅底白字。
/// </summary>
public static class DialogLook
{
    private static TrackFerryPalette Palette => AppServices.Instance.ThemeManager.CurrentPalette;

    public static ElementTheme Theme => Palette.IsDark ? ElementTheme.Dark : ElementTheme.Light;
    public static Brush Ink => new SolidColorBrush(Palette.Ink);
    public static Brush Line => new SolidColorBrush(Palette.Line);
    public static CornerRadius Corner => new(22);
}
