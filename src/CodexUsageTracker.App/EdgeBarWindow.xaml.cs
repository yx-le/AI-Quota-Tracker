using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using Forms = System.Windows.Forms;

namespace CodexUsageTracker.App;

public partial class EdgeBarWindow : Window
{
    private readonly TrackerController controller;
    private HwndSource? hwndSource;
    private int wheelDelta;
    public EdgeBarWindow(TrackerController controller)
    {
        InitializeComponent(); this.controller = controller; DataContext = controller.ViewModel; LocationChanged += (_, _) => controller.RepositionPanel();
        SourceInitialized += (_, _) =>
        {
            hwndSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            hwndSource?.AddHook(WndProc);
        };
        Closed += (_, _) => { hwndSource?.RemoveHook(WndProc); hwndSource = null; };
        IsVisibleChanged += (_, _) => { if (!IsVisible) wheelDelta = 0; };
    }
    private void OnHoverLeave(object sender, MouseEventArgs e) => wheelDelta = 0;
    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != 0x020A) return IntPtr.Zero;
        wheelDelta += (short)((wParam.ToInt64() >> 16) & 0xFFFF);
        if (Math.Abs(wheelDelta) >= 120)
        {
            controller.CycleProvider(wheelDelta < 0 ? 1 : -1);
            PulseGlyph();
            wheelDelta = 0;
        }
        handled = true;
        return IntPtr.Zero;
    }
    private void PulseGlyph()
    {
        var target = Quotas.IsVisible ? TopGlyphScale : SideGlyphScale;
        var pulse = new DoubleAnimation(1.28, 1.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
        target.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        target.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
    }
    public void Place()
    {
        var settings = controller.Settings;
        var horizontal = settings.Edge == "Top";
        Width = horizontal ? 132 : 28; Height = horizontal ? 28 : 132;
        Surface.Padding = horizontal ? new Thickness(6, 4, 6, 4) : new Thickness(2, 4, 2, 4);
        Quotas.Visibility = horizontal ? Visibility.Visible : Visibility.Collapsed;
        SideQuotas.Visibility = horizontal ? Visibility.Collapsed : Visibility.Visible;
        Quotas.Orientation = Orientation.Horizontal;
        var showGlyph = TrackerSettings.DefaultCardOrder.Count(settings.IsProviderEnabled) > 1;
        FiveBlock.Width = WeekBlock.Width = showGlyph ? 50 : 54;
        FiveBlock.Margin = new Thickness(0, 0, showGlyph ? 6 : 10, 0);
        var screen = Forms.Screen.AllScreens.FirstOrDefault(item => item.DeviceName == settings.EdgeMonitor) ?? Forms.Screen.PrimaryScreen!;
        var dpi = VisualTreeHelper.GetDpi(this); var area = screen.WorkingArea;
        var rect = EdgeBarPlacement.Place(new(area.Left / dpi.DpiScaleX, area.Top / dpi.DpiScaleY, area.Width / dpi.DpiScaleX, area.Height / dpi.DpiScaleY), settings.Edge, settings.EdgeOffset, Width, Height);
        Left = rect.Left; Top = rect.Top;
    }
    private void RightClickOpenDetails(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        controller.ToggleEdgeDetails();
    }
    private void MoveOrOpen(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        var before = new Point(Left, Top); DragMove();
        if (Math.Abs(Left - before.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(Top - before.Y) < SystemParameters.MinimumVerticalDragDistance)
        { controller.ToggleEdgeDetails(); return; }
        var screen = Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        var dpi = VisualTreeHelper.GetDpi(this); var work = screen.WorkingArea;
        var cursor = Forms.Cursor.Position;
        controller.Settings.Edge = EdgeBarPlacement.NearestEdge(new(work.Left, work.Top, work.Width, work.Height), cursor.X, cursor.Y);
        var horizontal = controller.Settings.Edge == "Top";
        Width = horizontal ? 132 : 28; Height = horizontal ? 28 : 132;
        var span = horizontal ? work.Width / dpi.DpiScaleX - Width : work.Height / dpi.DpiScaleY - Height;
        var position = horizontal ? Left - work.Left / dpi.DpiScaleX : Top - work.Top / dpi.DpiScaleY;
        controller.Settings.EdgeMonitor = screen.DeviceName;
        controller.Settings.EdgeOffset = span > 0 ? Math.Clamp(position / span, 0, 1) : 0;
        Place(); controller.SaveSettings(); controller.RepositionPanel();
    }
}
