using System.Windows;
using System.Windows.Controls;

namespace QuickLook.Plugin.WavLabelViewer;

/// <summary>미리보기와 같은 모양의 확인 창</summary>
internal static class ConfirmDialog
{
    public static bool IsOpen { get; private set; }

    /// <returns>첫 번째 버튼을 누르면 true, 두 번째 버튼을 누르거나 창을 닫으면 false</returns>
    public static bool Show(FrameworkElement source, string title, string text, string yes, string no)
    {
        var parent = Window.GetWindow(source);
        var result = false;

        var accept = new Button { Content = yes, Style = (Style)source.FindResource("AccentButton"), IsDefault = true, MinWidth = 76 };
        var reject = new Button { Content = no, Style = (Style)source.FindResource("FlatButton"), IsCancel = true, MinWidth = 76, Margin = new Thickness(6, 0, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(accept);
        buttons.Children.Add(reject);

        var foreground = (System.Windows.Media.Brush)source.FindResource("TextBrush");
        var panel = new StackPanel { Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = foreground, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = text, Margin = new Thickness(0, 6, 0, 0), Foreground = (System.Windows.Media.Brush)source.FindResource("SubTextBrush"), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(buttons);

        var window = new Window
        {
            Style = new Style(typeof(Window)), // QuickLook의 창 스타일은 최소 크기가 460×320이라 아래쪽이 비게 됨
            Title = title,
            Width = 380,
            SizeToContent = SizeToContent.Height,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Topmost = true,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI, Malgun Gothic"),
            Background = (System.Windows.Media.Brush)source.FindResource("PopupBrush"),
            BorderBrush = (System.Windows.Media.Brush)source.FindResource("LineBrush"),
            BorderThickness = new Thickness(1),
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
        };
        window.Resources.MergedDictionaries.Add(source.Resources); // 버튼 스타일이 쓰는 색
        window.Content = panel;
        if (parent is { IsVisible: true })
        {
            window.Owner = parent;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        accept.Click += (_, _) =>
        {
            result = true;
            window.Close();
        };
        window.Loaded += (_, _) =>
        {
            window.Activate();
            accept.Focus();
        };
        IsOpen = true;
        try
        {
            window.ShowDialog();
        }
        finally
        {
            IsOpen = false;
        }
        return result;
    }
}
