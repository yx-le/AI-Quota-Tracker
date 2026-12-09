using System.ComponentModel;
using System.Windows.Input;
using System.Windows.Media.Animation;

namespace CodexUsageTracker.App;

public partial class DetailsWindow : Window
{
    private readonly TrackerController controller;
    private Border? dragCard;
    private Point dragStartInPanel;
    private bool draggingCard;
    public bool SuppressAutoHide { get; set; }
    public DateTime LastAutoHiddenUtc { get; private set; }
    public DetailsWindow(TrackerController controller)
    {
        InitializeComponent(); this.controller = controller; DataContext = controller.ViewModel;
        GlassWindow.Enable(this, () => App.IsDarkTheme(controller.Settings.Theme));
        Closing += HideInsteadOfClose;
        Deactivated += (_, _) =>
        {
            if (IsVisible && !SuppressAutoHide)
            {
                LastAutoHiddenUtc = DateTime.UtcNow;
                Hide();
            }
        };
        UsageContent.SizeChanged += (_, _) =>
        {
            if (dragCard is null) UpdateCardMargins();
            controller.RepositionPanel();
        };
        ApplyCardOrder();
    }
    private void HideInsteadOfClose(object? sender, CancelEventArgs e) { e.Cancel = true; Hide(); }
    private async void Refresh(object sender, RoutedEventArgs e) => await controller.RefreshAsync();
    private void Settings(object sender, RoutedEventArgs e) => controller.ShowSettings();
    private void CycleProvider(object sender, RoutedEventArgs e) => controller.CycleProvider();
    public void ApplyCardOrder()
    {
        if (dragCard is not null) return;
        var map = new Dictionary<string, Border>(StringComparer.Ordinal)
        {
            ["Codex"] = CardCodex, ["GeminiApp"] = CardGeminiApp, ["Gemini"] = CardGemini, ["ClaudeGpt"] = CardClaudeGpt
        };
        var desired = TrackerSettings.NormalizeCardOrder(controller.Settings.CardOrder).Select(id => map[id]).ToList();
        if (!CardsPanel.Children.OfType<Border>().SequenceEqual(desired))
        {
            CardsPanel.Children.Clear();
            foreach (var card in desired) CardsPanel.Children.Add(card);
        }
        UpdateCardMargins();
    }
    private void UpdateCardMargins()
    {
        var visible = CardsPanel.Children.OfType<Border>().Where(c => c.Visibility == Visibility.Visible).ToList();
        for (var i = 0; i < visible.Count; i++)
            visible[i].Margin = new Thickness(0, 0, 0, i == visible.Count - 1 ? 4 : 7);
    }
    private void CardPointerDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border card) return;
        dragCard = card;
        dragStartInPanel = e.GetPosition(CardsPanel);
        draggingCard = false;
        card.CaptureMouse();
        e.Handled = true;
    }
    private void CardPointerMove(object sender, MouseEventArgs e)
    {
        if (!ReferenceEquals(sender, dragCard) || dragCard is null) return;
        if (e.LeftButton != MouseButtonState.Pressed) { FinishCardGesture(commitClick: false); return; }
        var pos = e.GetPosition(CardsPanel);
        if (!draggingCard)
        {
            if (Math.Abs(pos.Y - dragStartInPanel.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            draggingCard = true;
            dragCard.Opacity = 0.72;
        }
        var moved = false;
        while (true)
        {
            var visible = CardsPanel.Children.OfType<Border>().Where(c => c.Visibility == Visibility.Visible).ToList();
            var idx = visible.IndexOf(dragCard);
            if (idx < 0) break;
            if (idx > 0 && TrySwapWith(visible[idx - 1], pos.Y, swapAbove: true)) { moved = true; continue; }
            if (idx < visible.Count - 1 && TrySwapWith(visible[idx + 1], pos.Y, swapAbove: false)) { moved = true; continue; }
            break;
        }
        if (moved) UpdateCardMargins();
        e.Handled = true;
    }
    private bool TrySwapWith(Border neighbor, double pointerY, bool swapAbove)
    {
        if (dragCard is null) return false;
        var mid = neighbor.TranslatePoint(new Point(0, 0), CardsPanel).Y + neighbor.ActualHeight * 0.5;
        if (swapAbove ? pointerY >= mid : pointerY <= mid) return false;
        var dest = CardsPanel.Children.IndexOf(neighbor);
        CardsPanel.Children.Remove(dragCard);
        CardsPanel.Children.Insert(dest, dragCard);
        CardsPanel.UpdateLayout();
        return true;
    }
    private void CardPointerUp(object sender, MouseButtonEventArgs e)
    {
        if (!ReferenceEquals(sender, dragCard)) return;
        e.Handled = true;
        FinishCardGesture(commitClick: true);
    }
    private void CardLostCapture(object sender, MouseEventArgs e)
    {
        if (ReferenceEquals(sender, dragCard)) FinishCardGesture(commitClick: false);
    }
    private void FinishCardGesture(bool commitClick)
    {
        var card = dragCard;
        var wasDragging = draggingCard;
        dragCard = null; draggingCard = false;
        if (card is null) return;
        card.Opacity = 1;
        if (card.IsMouseCaptured) card.ReleaseMouseCapture();
        if (wasDragging)
        {
            UpdateCardMargins();
            var order = CardsPanel.Children.OfType<Border>().Select(c => c.Tag as string ?? "").Where(t => t.Length > 0).ToArray();
            controller.SetCardOrder(order);
        }
        else if (commitClick && card.Tag is string provider)
            controller.SetActiveProvider(provider);
    }
    private void Collapse(object sender, RoutedEventArgs e) => Hide();
    public void ShowWithFade()
    {
        BeginAnimation(OpacityProperty, null);
        if (SuppressAutoHide)
        {
            Opacity = 1;
            Show();
            return;
        }
        Opacity = 0;
        Show();
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        BeginAnimation(OpacityProperty, fade);
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (SettingsHost.Visibility == Visibility.Visible) ShowUsagePage(); else Hide();
            e.Handled = true;
            return;
        }
        if ((e.Key == Key.F5 || (e.Key == Key.R && (Keyboard.Modifiers & ModifierKeys.Control) != 0)) && !IsSettingsPage)
        {
            _ = controller.RefreshAsync();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.OemComma && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            if (IsSettingsPage) ShowUsagePage(); else controller.ShowSettings();
            e.Handled = true;
        }
    }
    public bool IsSettingsPage => SettingsHost.Visibility == Visibility.Visible;
    public void ShowSettingsPage()
    {
        if (IsSettingsPage) return;
        UsagePage.Visibility = Visibility.Collapsed;
        SettingsHost.Content = new SettingsPage(controller);
        SettingsHost.Visibility = Visibility.Visible;
        controller.RepositionPanel();
    }
    public void ShowUsagePage()
    {
        SettingsHost.Visibility = Visibility.Collapsed; SettingsHost.Content = null;
        UsagePage.Visibility = Visibility.Visible;
        ApplyCardOrder();
        controller.RepositionPanel();
    }
    public double PreferredHeight(double width)
    {
        // Measure the full page rather than a fixed viewport. The placement helper
        // limits the resulting window only when the monitor cannot fit the content.
        var content = IsSettingsPage && SettingsHost.Content is SettingsPage settings
            ? (FrameworkElement)settings.FindName("SettingsContent") : UsageContent;
        content.Measure(new Size(Math.Max(1, width - 7), double.PositiveInfinity));
        return Math.Max(460, Math.Ceiling(content.DesiredSize.Height) + (IsSettingsPage ? 144 : 64));
    }
}
