using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace CodexUsageTracker.App;

public partial class WidgetWindow : Window
{
    private readonly TrackerController controller;
    private readonly WidgetDragGesture gesture = new();
    private readonly DispatcherTimer leaveTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private HwndSource? hwndSource;
    private int wheelDelta;
    private bool showingBack;
    private bool targetBack;
    private bool flipping;
    public WidgetWindow(TrackerController controller)
    {
        InitializeComponent(); this.controller = controller; DataContext = controller.ViewModel;
        Left = controller.Settings.Left ?? SystemParameters.WorkArea.Right - Width - 24;
        Top = controller.Settings.Top ?? SystemParameters.WorkArea.Bottom - Height - 24;
        leaveTimer.Tick += (_, _) => { leaveTimer.Stop(); if (!IsMouseOver && !gesture.IsActive) RequestFlip(false); };
        SourceInitialized += (_, _) =>
        {
            ClampPosition();
            hwndSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            hwndSource?.AddHook(WndProc);
        };
        Closed += (_, _) => { leaveTimer.Stop(); hwndSource?.RemoveHook(WndProc); hwndSource = null; };
        LostMouseCapture += (_, _) => { if (gesture.IsActive) FinishGesture(openOnClick: false); };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) return;
            leaveTimer.Stop(); wheelDelta = 0;
            if (gesture.IsActive) FinishGesture(openOnClick: false);
        };
    }
    public void SetFlipped(bool back)
    {
        leaveTimer.Stop();
        targetBack = back;
        showingBack = back;
        flipping = false;
        FrontFace.Visibility = back ? Visibility.Collapsed : Visibility.Visible;
        BackFace.Visibility = back ? Visibility.Visible : Visibility.Collapsed;
        CoinScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        CoinScale.ScaleX = 1;
    }
    private void OnHoverEnter(object sender, MouseEventArgs e)
    {
        leaveTimer.Stop();
        if (!gesture.IsActive) RequestFlip(true);
    }
    private void OnHoverLeave(object sender, MouseEventArgs e)
    {
        wheelDelta = 0;
        if (!gesture.IsActive) { leaveTimer.Stop(); leaveTimer.Start(); }
    }
    private void RequestFlip(bool back)
    {
        targetBack = back;
        if (flipping || showingBack == back) return;
        FlipCoin();
    }
    private void FlipCoin()
    {
        flipping = true;
        var half = TimeSpan.FromMilliseconds(110);
        var shrink = new DoubleAnimation(1, 0, half) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } };
        shrink.Completed += (_, _) =>
        {
            showingBack = !showingBack;
            FrontFace.Visibility = showingBack ? Visibility.Collapsed : Visibility.Visible;
            BackFace.Visibility = showingBack ? Visibility.Visible : Visibility.Collapsed;
            var expand = new DoubleAnimation(0, 1, half) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
            expand.Completed += (_, _) => { flipping = false; if (showingBack != targetBack) FlipCoin(); };
            CoinScale.BeginAnimation(ScaleTransform.ScaleXProperty, expand);
        };
        CoinScale.BeginAnimation(ScaleTransform.ScaleXProperty, shrink);
    }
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
        var target = showingBack ? BackHeaderScale : FrontGlyphScale;
        var pulse = new DoubleAnimation(1.28, 1.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
        target.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        target.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
    }
    public void ClampPosition()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out var rect)) return;
        // Work in native pixels so monitor origins and mixed display scales agree.
        var areas = System.Windows.Forms.Screen.AllScreens.Select(screen => screen.WorkingArea)
            .Select(area => new LayoutRect(area.Left, area.Top, area.Width, area.Height)).ToArray();
        var placement = WidgetPlacement.InsideNearestWorkArea(new(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top), areas);
        SetWindowPos(handle, IntPtr.Zero, (int)placement.Left, (int)placement.Top, 0, 0, 0x0001 | 0x0004 | 0x0010);
    }
    private void PointerDown(object sender, MouseButtonEventArgs e)
    {
        // Own the capture before Button can capture the pointer and consume movement.
        e.Handled = true;
        if (!CaptureMouse()) return;
        var point = PointToScreen(e.GetPosition(this));
        var dpi = VisualTreeHelper.GetDpi(this);
        gesture.Begin(point.X, point.Y, Left, Top, dpi.DpiScaleX, dpi.DpiScaleY,
            SystemParameters.MinimumHorizontalDragDistance, SystemParameters.MinimumVerticalDragDistance);
    }
    private void PointerMove(object sender, MouseEventArgs e)
    {
        if (!gesture.IsActive) return;
        e.Handled = true;
        if (e.LeftButton != MouseButtonState.Pressed) { FinishGesture(openOnClick: false); return; }
        var point = PointToScreen(e.GetPosition(this));
        if (gesture.Move(point.X, point.Y) is not { } position) return;
        Left = position.Left; Top = position.Top;
        controller.RepositionPanel();
    }
    private void PointerUp(object sender, MouseButtonEventArgs e)
    {
        if (!gesture.IsActive) return;
        e.Handled = true;
        FinishGesture(openOnClick: true);
    }
    private void FinishGesture(bool openOnClick)
    {
        var moved = gesture.End(); // Clear state before releasing capture (which raises an event).
        ReleaseMouseCapture();
        if (moved)
        {
            ClampPosition();
            controller.RepositionPanel();
            controller.Settings.Left = Left; controller.Settings.Top = Top; controller.SaveSettings();
            RequestFlip(IsMouseOver);
        }
        else if (openOnClick)
            controller.ToggleDetails();
    }
    private void RightClickOpenDetails(object sender, MouseButtonEventArgs e) { e.Handled = true; controller.ToggleDetails(); }
    // Keyboard and accessibility activation opens details.
    private void OpenDetails(object sender, RoutedEventArgs e) => controller.ToggleDetails();
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr handle, out NativeRect rectangle);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr handle, IntPtr after, int x, int y, int width, int height, uint flags);
}
