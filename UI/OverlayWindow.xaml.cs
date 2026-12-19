using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using MagniReader.Helpers;

namespace MagniReader.UI;

/// <summary>
/// Overlay that highlights the text being read on screen:
///   - The rest of the screen is dimmed and a gold border surrounds the text element
///   - A box sits over the word being spoken and glides to the next word as
///     speech advances (word positions come from <see cref="Core.WordLocator"/>)
/// </summary>
public partial class OverlayWindow : Window
{
    private double _dimOpacity = 0.6;
    private Color _highlightColor = Colors.Gold;
    private bool _isShowing;
    private string _fullText = string.Empty;
    private double _screenW, _screenH; // canvas size, overlay DIPs

    // Where the overlay window really is (physical pixels) and the DPI scale WPF is
    // drawing it with. Both are read back from Windows every time the overlay is placed,
    // never cached across readings: displays, scaling and the monitor Windows puts this
    // window on all change while the app runs (sleep/wake, docking, RDP...).
    private Int32Rect _originPx;
    private double _scaleX = 1.0, _scaleY = 1.0; // device pixels per DIP

    // Current text element rect (in overlay DIPs), and as given (physical pixels),
    // so it can be laid out again if the displays change mid-reading.
    private Rect _holeRect;
    private Rect _holeSourcePx = Rect.Empty;
    private bool _relayoutQueued;

    // Current word box rect (in overlay DIPs), Rect.Empty when hidden
    private Rect _wordRect = Rect.Empty;
    private static readonly Duration WordMoveDuration = new(TimeSpan.FromMilliseconds(60));

    /// <summary>
    /// Raised when the highlighted box is placed or moves to another element.
    /// Gives the box in physical screen pixels (for the playback controls that sit on top of it).
    /// </summary>
    public event Action<Rect>? HighlightBoxChanged;

    /// <summary>The highlighted box in physical screen pixels.</summary>
    public Rect HighlightBoxOnScreen => new(
        _originPx.X + _holeRect.X * _scaleX, _originPx.Y + _holeRect.Y * _scaleY,
        _holeRect.Width * _scaleX, _holeRect.Height * _scaleY);

    public OverlayWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;

        // Displays or scaling changed (monitor woke up, dock, RDP, scale setting) or
        // Windows moved the overlay to a monitor with another DPI: place it again.
        DpiChanged += (_, _) => QueueRelayout();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        Closed += (_, _) => Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => QueueRelayout();

    private void QueueRelayout()
    {
        if (_relayoutQueued) return;
        _relayoutQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _relayoutQueued = false;
            if (!_isShowing) return; // placed afresh on the next reading anyway
            PlaceOverScreen();
            _holeRect = ScaleAndPosition(_holeSourcePx);
            LayoutHighlight(_holeRect);
            HideWordBox(); // reappears on the next word, at the right place
            HighlightBoxChanged?.Invoke(HighlightBoxOnScreen);
        });
    }

    /// <summary>
    /// Makes the overlay cover the whole virtual screen, in physical pixels read now,
    /// then reads back where it ended up and the DPI WPF draws it with.
    /// Returns true if any of that changed since the last call.
    /// </summary>
    private bool PlaceOverScreen()
    {
        var vs = ScreenPlacement.VirtualScreenPx();
        var placed = ScreenPlacement.Place(new WindowInteropHelper(this).Handle,
            vs.X, vs.Y, vs.Width, vs.Height);
        var dpi = ScreenPlacement.CurrentDpi(this);

        bool changed = !placed.Equals(_originPx) ||
                       dpi.DpiScaleX != _scaleX || dpi.DpiScaleY != _scaleY;

        _originPx = placed;
        _scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        _scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
        _screenW = placed.Width / _scaleX;
        _screenH = placed.Height / _scaleY;
        OverlayCanvas.Width = _screenW;
        OverlayCanvas.Height = _screenH;
        return changed;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            var style = NativeInterop.GetWindowLong(hwnd, NativeInterop.GWL_EXSTYLE);
            NativeInterop.SetWindowLong(hwnd, NativeInterop.GWL_EXSTYLE,
                style | NativeInterop.WS_EX_TOOLWINDOW);

            // Keep the overlay out of screen captures, so the OCR screenshot of
            // the next element isn't dimmed or covered by the word box.
            // Best effort: needs Windows 10 2004 or later.
            try { NativeInterop.SetWindowDisplayAffinity(hwnd, NativeInterop.WDA_EXCLUDEFROMCAPTURE); }
            catch { }
        }
    }

    public void ShowOverlay(Rect sourceRect, string fullText, string languageName = "")
    {
        _fullText = fullText;
        _isShowing = true;

        BeginAnimation(OpacityProperty, null);
        Opacity = 1.0;

        // Cover the entire virtual screen, as it is now
        PlaceOverScreen();

        // Convert physical pixels → overlay DIPs and position
        _holeSourcePx = sourceRect;
        _holeRect = ScaleAndPosition(sourceRect);
        LayoutHighlight(_holeRect);

        // Word box starts hidden until the first word is located
        ApplyWordBoxColor();
        HideWordBox();

        Visibility = Visibility.Visible;
        Activate();

        // Showing the window can still change its DPI (Windows applies a monitor's DPI to
        // a hidden window lazily): check once more now that it's on screen.
        if (PlaceOverScreen())
        {
            _holeRect = ScaleAndPosition(sourceRect);
            LayoutHighlight(_holeRect);
        }
        HighlightBoxChanged?.Invoke(HighlightBoxOnScreen);
    }

    /// <summary>
    /// Moves the overlay to a new text element for continuous reading.
    /// </summary>
    public void MoveToElement(Rect sourceRect, string newText)
    {
        if (!_isShowing) return;

        _fullText = newText;

        Dispatcher.BeginInvoke(() =>
        {
            _holeSourcePx = sourceRect;
            _holeRect = ScaleAndPosition(sourceRect);
            LayoutHighlight(_holeRect);

            // New element: the word box reappears on its first word
            HideWordBox();
            HighlightBoxChanged?.Invoke(HighlightBoxOnScreen);
        });
    }

    /// <summary>
    /// Moves the word box over the word being spoken.
    /// <paramref name="physicalRect"/> is in physical screen pixels (as returned
    /// by UI Automation / OCR). Pass null when the word's position is unknown:
    /// the box then stays on the previous word rather than flickering.
    /// Must be called on the UI thread.
    /// </summary>
    public void HighlightWord(Rect? physicalRect)
    {
        if (!_isShowing || physicalRect is not Rect r || r.IsEmpty || r.Width <= 0 || r.Height <= 0)
            return;

        var target = ToOverlay(r, pad: 3);
        if (!(target.Width > 0) || !(target.Height > 0)) return; // off this screen (or NaN)

        // Ignore words that are scrolled out of the highlighted element
        if (!_holeRect.IntersectsWith(target)) return;

        bool wasHidden = _wordRect.IsEmpty || WordBox.Visibility != Visibility.Visible;
        // Jump instead of gliding when moving to another line, so the box
        // doesn't slide diagonally across the text.
        bool newLine = !wasHidden && Math.Abs(target.Y - _wordRect.Y) > _wordRect.Height / 2;

        _wordRect = target;

        if (wasHidden || newLine)
        {
            StopWordBoxAnimations();
            Canvas.SetLeft(WordBox, target.X);
            Canvas.SetTop(WordBox, target.Y);
            WordBox.Width = target.Width;
            WordBox.Height = target.Height;
            WordBox.Visibility = Visibility.Visible;
            return;
        }

        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        AnimateTo(Canvas.LeftProperty, target.X, ease);
        AnimateTo(Canvas.TopProperty, target.Y, ease);
        AnimateTo(WidthProperty, target.Width, ease);
        AnimateTo(HeightProperty, target.Height, ease);
    }

    private void AnimateTo(DependencyProperty property, double to, IEasingFunction ease)
    {
        var anim = new DoubleAnimation(to, WordMoveDuration)
        {
            EasingFunction = ease,
            FillBehavior = FillBehavior.HoldEnd,
        };
        WordBox.BeginAnimation(property, anim, HandoffBehavior.SnapshotAndReplace);
    }

    private void StopWordBoxAnimations()
    {
        WordBox.BeginAnimation(Canvas.LeftProperty, null);
        WordBox.BeginAnimation(Canvas.TopProperty, null);
        WordBox.BeginAnimation(WidthProperty, null);
        WordBox.BeginAnimation(HeightProperty, null);
    }

    private void HideWordBox()
    {
        StopWordBoxAnimations();
        WordBox.Visibility = Visibility.Collapsed;
        _wordRect = Rect.Empty;
    }

    private void ApplyWordBoxColor()
    {
        WordBoxBorderBrush.Color = _highlightColor;
        WordBoxFillBrush.Color = _highlightColor;
        WordBoxGlow.Color = _highlightColor;
    }

    public void HideOverlay()
    {
        if (!_isShowing) return;
        _isShowing = false;

        Dispatcher.BeginInvoke(() =>
        {
            var fadeOut = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(150));
            fadeOut.Completed += (s, e) =>
            {
                Visibility = Visibility.Collapsed;
                BeginAnimation(OpacityProperty, null);
                Opacity = 1.0;
                HighlightBorder.Visibility = Visibility.Collapsed;
                HideWordBox();
            };
            BeginAnimation(OpacityProperty, fadeOut);
        });
    }

    public void UpdateSettings(double dimOpacity, string highlightColorHex)
    {
        _dimOpacity = dimOpacity;
        try { _highlightColor = (Color)ColorConverter.ConvertFromString(highlightColorHex); }
        catch { _highlightColor = Colors.Gold; }
    }

    // --- Private helpers ---

    private Rect ScaleAndPosition(Rect sourceRect) => ToOverlay(sourceRect, pad: 6);

    /// <summary>
    /// Converts a physical-pixel screen rect to overlay canvas coordinates (DIPs),
    /// adding <paramref name="pad"/> on each side and clamping to the screen.
    /// </summary>
    private Rect ToOverlay(Rect sourceRect, double pad)
    {
        if (sourceRect.IsEmpty) return new Rect(0, 0, 0, 0);

        // Physical pixels relative to the overlay's real top-left corner → DIPs at the
        // overlay's current DPI.
        var scaled = new Rect(
            (sourceRect.X - _originPx.X) / _scaleX,
            (sourceRect.Y - _originPx.Y) / _scaleY,
            sourceRect.Width / _scaleX,
            sourceRect.Height / _scaleY);

        // Clamp each edge to the screen. A rect partly or wholly off this screen (text
        // scrolled away, a word on another monitor) used to give a negative width,
        // which WPF rejects with an exception that closed the app.
        double left = Math.Clamp(scaled.X - pad, 0, _screenW);
        double top = Math.Clamp(scaled.Y - pad, 0, _screenH);
        double right = Math.Clamp(scaled.Right + pad, 0, _screenW);
        double bottom = Math.Clamp(scaled.Bottom + pad, 0, _screenH);

        return new Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    private void LayoutHighlight(Rect hole)
    {
        // Dim rects around the cutout
        DimBackground.Visibility = Visibility.Collapsed;
        var dimBrush = new SolidColorBrush(Color.FromArgb((byte)(_dimOpacity * 255), 0, 0, 0));
        PositionDim(DimTop, 0, 0, _screenW, hole.Y, dimBrush);
        PositionDim(DimBottom, 0, hole.Y + hole.Height, _screenW, _screenH - (hole.Y + hole.Height), dimBrush);
        PositionDim(DimLeft, 0, hole.Y, hole.X, hole.Height, dimBrush);
        PositionDim(DimRight, hole.X + hole.Width, hole.Y, _screenW - (hole.X + hole.Width), hole.Height, dimBrush);

        // Highlight border
        Canvas.SetLeft(HighlightBorder, hole.X);
        Canvas.SetTop(HighlightBorder, hole.Y);
        HighlightBorder.Width = hole.Width;
        HighlightBorder.Height = hole.Height;
        HighlightBrush.Color = _highlightColor;
        if (HighlightBorder.Effect is System.Windows.Media.Effects.DropShadowEffect glow)
            glow.Color = _highlightColor;
        HighlightBorder.Visibility = Visibility.Visible;
    }

    private static void PositionDim(System.Windows.Shapes.Rectangle rect,
        double x, double y, double w, double h, Brush fill)
    {
        Canvas.SetLeft(rect, x);
        Canvas.SetTop(rect, y);
        rect.Width = Math.Max(0, w);
        rect.Height = Math.Max(0, h);
        rect.Fill = fill;
    }
}
