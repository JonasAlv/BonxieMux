using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Skua.Shared.Avalonia.Controls.Icons;
using Skua.Shared.Avalonia.Theming;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skua.App.Avalonia.Services.Host;

/// <summary>
/// Owns tab pointer-drag reordering, tear-off ghost preview rendering, and out-of-strip detach detection
/// for <see cref="Views.TabbedHostWindow"/>.
/// </summary>
internal sealed class TabDragReorderController : IDisposable
{
    private static readonly Cursor s_horizontalDragCursor = new(StandardCursorType.SizeWestEast);
    private static readonly Cursor s_dragMoveCursor = new(StandardCursorType.DragMove);

    private readonly Window _hostWindow;
    private readonly TabControl _tabControl;
    private readonly Func<TabItem, string> _getTabTitle;
    private readonly Action<TabItem, PixelPoint> _detachTab;
    private readonly Action<Action> _runIgnoringSelectionChange;

    private TabItem? _draggedTab;
    private Point _dragStartPos;
    private bool _isDraggingTab;
    private TearOffGhostWindow? _ghostWindow;
    private int _lastGhostX = int.MinValue;
    private int _lastGhostY = int.MinValue;
    private bool _lastGhostAsWindow = true;

    public TabDragReorderController(
        Window hostWindow,
        TabControl tabControl,
        Func<TabItem, string> getTabTitle,
        Action<TabItem, PixelPoint> detachTab,
        Action<Action> runIgnoringSelectionChange)
    {
        _hostWindow = hostWindow;
        _tabControl = tabControl;
        _getTabTitle = getTabTitle;
        _detachTab = detachTab;
        _runIgnoringSelectionChange = runIgnoringSelectionChange;

        _hostWindow.AddHandler(InputElement.PointerMovedEvent, OnWindowPointerMoved, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        _hostWindow.AddHandler(InputElement.PointerReleasedEvent, OnWindowPointerReleased, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        _hostWindow.AddHandler(InputElement.PointerCaptureLostEvent, OnWindowPointerCaptureLost, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
    }

    public void BeginCandidate(TabItem tab, Point startPos)
    {
        _draggedTab = tab;
        _dragStartPos = startPos;
        _isDraggingTab = false;
    }

    public void Dispose()
    {
        _hostWindow.RemoveHandler(InputElement.PointerMovedEvent, OnWindowPointerMoved);
        _hostWindow.RemoveHandler(InputElement.PointerReleasedEvent, OnWindowPointerReleased);
        _hostWindow.RemoveHandler(InputElement.PointerCaptureLostEvent, OnWindowPointerCaptureLost);

        try
        {
            _ghostWindow?.Close();
            _ghostWindow = null;
        }
        catch
        {
        }
    }

    private void OnWindowPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_draggedTab != null)
        {
            try { e.Pointer.Capture(_hostWindow); } catch { }
            return;
        }

        HideGhostPreview();
        _isDraggingTab = false;
    }

    private void OnWindowPointerMoved(object? sender, PointerEventArgs ev)
    {
        if (_draggedTab == null)
            return;

        PointerPointProperties prop = ev.GetCurrentPoint(_hostWindow).Properties;
        if (!prop.IsLeftButtonPressed)
        {
            ev.Pointer.Capture(null);
            HideGhostPreview();
            ClearTabDragVisuals(_draggedTab);
            _draggedTab = null;
            _isDraggingTab = false;
            return;
        }

        Point currentPoint = ev.GetPosition(_hostWindow);
        Vector diff = currentPoint - _dragStartPos;
        if (!_isDraggingTab && (Math.Abs(diff.X) > 6 || Math.Abs(diff.Y) > 6))
        {
            _isDraggingTab = true;
            ApplyTabDragVisuals(_draggedTab);
        }

        if (!_isDraggingTab)
            return;

        if (ev.Pointer.Captured != _hostWindow)
            ev.Pointer.Capture(_hostWindow);

        if (IsOutsideTabStrip(currentPoint))
        {
            int targetX = (int)(_hostWindow.Position.X + currentPoint.X - 200);
            int targetY = (int)(_hostWindow.Position.Y + currentPoint.Y - 16);
            ShowGhostPreview(_getTabTitle(_draggedTab), targetX, targetY, asWindow: true);
        }
        else
        {
            int tabGhostX = (int)(_hostWindow.Position.X + currentPoint.X - 40);
            int tabGhostY = (int)(_hostWindow.Position.Y + currentPoint.Y - 17);
            ShowGhostPreview(_getTabTitle(_draggedTab), tabGhostX, tabGhostY, asWindow: false);
            ReorderTabAt(currentPoint);
        }

        ev.Handled = true;
    }

    private void OnWindowPointerReleased(object? sender, PointerReleasedEventArgs ev)
    {
        if (_draggedTab == null)
            return;

        TabItem tabToProcess = _draggedTab;
        bool wasDragging = _isDraggingTab;

        ev.Pointer.Capture(null);
        HideGhostPreview();
        ClearTabDragVisuals(tabToProcess);
        _draggedTab = null;
        _isDraggingTab = false;

        if (!wasDragging)
            return;

        Point releasePoint = ev.GetPosition(_hostWindow);
        if (IsOutsideTabStrip(releasePoint))
        {
            int targetX = (int)(_hostWindow.Position.X + releasePoint.X - 200);
            int targetY = (int)(_hostWindow.Position.Y + releasePoint.Y - 16);
            _detachTab(tabToProcess, new PixelPoint(targetX, targetY));
        }

        ev.Handled = true;
    }

    private bool IsOutsideTabStrip(Point point)
    {
        Point? tabCtrlPos = _tabControl.TranslatePoint(new Point(0, 0), _hostWindow);
        double tabTop = tabCtrlPos?.Y ?? 0;
        double tabBottom = tabTop + Math.Max(_tabControl.Bounds.Height, 34);

        return point.Y < tabTop - 15 ||
               point.Y > tabBottom + 30 ||
               point.X < -15 ||
               point.X > _hostWindow.Bounds.Width + 15;
    }

    private void ReorderTabAt(Point currentPoint)
    {
        if (_draggedTab == null)
            return;

        int currentIndex = _tabControl.Items.IndexOf(_draggedTab);
        if (currentIndex < 0)
            return;

        List<TabItem> tabItems = _tabControl.Items.OfType<TabItem>().ToList();
        foreach (TabItem otherTab in tabItems)
        {
            if (otherTab == _draggedTab)
                continue;

            Point? otherBounds = otherTab.TranslatePoint(new Point(0, 0), _hostWindow);
            if (!otherBounds.HasValue)
                continue;

            double otherCenterX = otherBounds.Value.X + (otherTab.Bounds.Width / 2.0);
            int otherIndex = _tabControl.Items.IndexOf(otherTab);
            bool shouldMoveRight = currentIndex < otherIndex && currentPoint.X > otherCenterX;
            bool shouldMoveLeft = currentIndex > otherIndex && currentPoint.X < otherCenterX;
            if (!shouldMoveRight && !shouldMoveLeft)
                continue;

            _runIgnoringSelectionChange(() =>
            {
                _tabControl.Items.Remove(_draggedTab);
                _tabControl.Items.Insert(otherIndex, _draggedTab);
                _tabControl.SelectedItem = _draggedTab;
            });
            ApplyTabDragVisuals(_draggedTab);
            break;
        }
    }

    private void ShowGhostPreview(string title, int screenX, int screenY, bool asWindow)
    {
        if (OperatingSystem.IsLinux())
        {
            _hostWindow.Cursor = asWindow ? s_dragMoveCursor : s_horizontalDragCursor;
            return;
        }

        _ghostWindow ??= new TearOffGhostWindow();
        bool modeChanged = _lastGhostAsWindow != asWindow;
        _lastGhostAsWindow = asWindow;
        _ghostWindow.SetMode(asWindow);
        _ghostWindow.UpdateTitle(title);

        if (!_ghostWindow.IsVisible)
        {
            _ghostWindow.Position = new PixelPoint(screenX, screenY);
            _lastGhostX = screenX;
            _lastGhostY = screenY;
            _ghostWindow.Show();
        }
        else if (modeChanged || Math.Abs(screenX - _lastGhostX) >= 2 || Math.Abs(screenY - _lastGhostY) >= 2)
        {
            _ghostWindow.Position = new PixelPoint(screenX, screenY);
            _lastGhostX = screenX;
            _lastGhostY = screenY;
        }
    }

    private void HideGhostPreview()
    {
        if (_ghostWindow != null && _ghostWindow.IsVisible)
        {
            _ghostWindow.Hide();
            _lastGhostX = int.MinValue;
            _lastGhostY = int.MinValue;
        }
    }

    private void ApplyTabDragVisuals(TabItem tab)
    {
        if (!tab.Classes.Contains("tab-dragging"))
            tab.Classes.Add("tab-dragging");

        if (tab.Header is StackPanel sp)
            UiTokens.Bind(sp, Panel.BackgroundProperty, UiTokens.SkuaSelectionBrush);

        _hostWindow.Cursor = s_horizontalDragCursor;
    }

    private void ClearTabDragVisuals(TabItem tab)
    {
        tab.Classes.Remove("tab-dragging");
        if (tab.Header is StackPanel sp)
            sp.Background = Brushes.Transparent;

        _hostWindow.Cursor = Cursor.Default;
    }

    private sealed class TearOffGhostWindow : Window
    {
        private readonly TextBlock _titleText;
        private readonly Border _bodyArea;
        private readonly Border _rootBorder;
        private readonly Border _titleBorder;
        private bool _isWindowMode = true;

        public TearOffGhostWindow()
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            WindowDecorations = global::Avalonia.Controls.WindowDecorations.None;
            ShowInTaskbar = false;
            CanResize = false;
            ShowActivated = false;
            Focusable = false;
            Width = 948;
            Height = 600;
            Opacity = 0.85;
            Background = Brushes.Transparent;
            Topmost = true;
            IsHitTestVisible = false;

            double padMd = UiTokens.GetDouble(UiTokens.UiGapMd, 8);
            double padBase = UiTokens.GetDouble(UiTokens.UiGapBase, 10);
            double cardRadius = UiTokens.GetDouble(UiTokens.UiRadiusCard, 6);

            _titleText = new TextBlock
            {
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(padMd, 0, padMd, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            UiTokens.Bind(_titleText, TextBlock.ForegroundProperty, UiTokens.SkuaTextBrush);
            UiTokens.Bind(_titleText, TextBlock.FontSizeProperty, UiTokens.UiFontBody);

            var titleRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(padBase, 0, padBase, 0),
                Children = { _titleText }
            };

            var ghostIcon = new Codicon { Kind = CodiconKind.OpenInWindow };
            UiTokens.Bind(ghostIcon, Codicon.WidthProperty, UiTokens.UiIconLg);
            UiTokens.Bind(ghostIcon, Codicon.HeightProperty, UiTokens.UiIconLg);
            UiTokens.Bind(ghostIcon, Codicon.ForegroundProperty, UiTokens.SkuaAccentBrush);

            _bodyArea = new Border
            {
                [Grid.RowProperty] = 1,
                Child = new Viewbox
                {
                    Stretch = Stretch.Uniform,
                    Opacity = 0.3,
                    Child = ghostIcon
                }
            };

            _titleBorder = new Border
            {
                CornerRadius = new CornerRadius(cardRadius, cardRadius, 0, 0),
                Child = titleRow
            };
            UiTokens.Bind(_titleBorder, Border.BackgroundProperty, UiTokens.SkuaSurfaceBrush);

            _rootBorder = new Border
            {
                Child = new Grid
                {
                    RowDefinitions = new RowDefinitions($"{UiTokens.GetDouble(UiTokens.UiControlHeight, 32)},*"),
                    Children =
                    {
                        _titleBorder,
                        _bodyArea
                    }
                }
            };
            UiTokens.Bind(_rootBorder, Border.BackgroundProperty, UiTokens.SkuaPageBrush);
            UiTokens.Bind(_rootBorder, Border.BorderBrushProperty, UiTokens.SkuaAccentBrush);
            UiTokens.Bind(_rootBorder, Border.BorderThicknessProperty, UiTokens.UiFocusBorderThickness);
            UiTokens.Bind(_rootBorder, Border.CornerRadiusProperty, UiTokens.UiRadiusCard);

            Content = _rootBorder;
        }

        public void SetMode(bool asWindow)
        {
            if (_isWindowMode == asWindow)
                return;

            _isWindowMode = asWindow;
            if (asWindow)
            {
                Width = 948;
                Height = 600;
                _bodyArea.IsVisible = true;
                UiTokens.Bind(_rootBorder, Border.CornerRadiusProperty, UiTokens.UiRadiusCard);
                _titleBorder.CornerRadius = new CornerRadius(6, 6, 0, 0);
            }
            else
            {
                Width = 140;
                Height = 34;
                _bodyArea.IsVisible = false;
                UiTokens.Bind(_rootBorder, Border.CornerRadiusProperty, UiTokens.UiRadiusCard);
                UiTokens.Bind(_titleBorder, Border.CornerRadiusProperty, UiTokens.UiRadiusControl);
            }
        }

        public void UpdateTitle(string title) =>
            _titleText.Text = string.IsNullOrWhiteSpace(title) ? "Skua Client" : title;
    }
}
