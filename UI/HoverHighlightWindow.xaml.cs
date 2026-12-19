using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using MagniReader.Helpers;

namespace MagniReader.UI;

/// <summary>
/// Lightweight topmost overlay that shows a glowing gold border around
/// the UI element under the cursor when Ctrl+Alt is held.
/// Click-through, no text, no magnification — just a clean highlight.
/// </summary>
public partial class HoverHighlightWindow : Window
{
    private Rect _currentRect = Rect.Empty;

    public HoverHighlightWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            var style = NativeInterop.GetWindowLong(hwnd, NativeInterop.GWL_EXSTYLE);
            NativeInterop.SetWindowLong(hwnd, NativeInterop.GWL_EXSTYLE,
                style | NativeInterop.WS_EX_TRANSPARENT | NativeInterop.WS_EX_TOOLWINDOW);
        }
    }

    /// <summary>
    /// Shows a gold border around the given screen rect (physical pixels).
    /// </summary>
    public void HighlightElement(Rect physicalRect, string _unused = "")
    {
        if (physicalRect == _currentRect && Visibility == Visibility.Visible)
            return;

        _currentRect = physicalRect;

        // Place the window in physical pixels, the space the rect is in. (It used to be
        // converted to DIPs with a DPI scale read once at startup, which went wrong for
        // good as soon as the window moved to a monitor with another scale, or the
        // scaling changed, until the app was restarted.)
        double scale = ScreenPlacement.MonitorScaleAt(
            physicalRect.X + physicalRect.Width / 2, physicalRect.Y + physicalRect.Height / 2);
        int pad = (int)Math.Round(4 * scale);
        int x = (int)Math.Floor(physicalRect.X) - pad;
        int y = (int)Math.Floor(physicalRect.Y) - pad;
        int w = (int)Math.Ceiling(physicalRect.Width) + pad * 2;
        int h = (int)Math.Ceiling(physicalRect.Height) + pad * 2;
        ScreenPlacement.Place(new WindowInteropHelper(this).Handle, x, y, w, h);

        // Fade in
        if (Visibility != Visibility.Visible)
        {
            Visibility = Visibility.Visible;
            var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            GlowBorder.BeginAnimation(OpacityProperty, fadeIn);
        }
        else
        {
            GlowBorder.BeginAnimation(OpacityProperty, null);
            GlowBorder.Opacity = 1;
        }
    }

    /// <summary>
    /// Smoothly hides the highlight.
    /// </summary>
    public void HideHighlight()
    {
        if (Visibility != Visibility.Visible) return;

        var fadeOut = new DoubleAnimation(GlowBorder.Opacity, 0, TimeSpan.FromMilliseconds(100));
        fadeOut.Completed += (s, e) =>
        {
            Visibility = Visibility.Collapsed;
            _currentRect = Rect.Empty;
        };
        GlowBorder.BeginAnimation(OpacityProperty, fadeOut);
    }

    public void SetHighlightColor(Color color)
    {
        GlowBorder.BorderBrush = new SolidColorBrush(color);
        GlowBorder.Background = new SolidColorBrush(color) { Opacity = 0.05 };
        if (GlowBorder.Effect is System.Windows.Media.Effects.DropShadowEffect fx)
            fx.Color = color;
    }
}
