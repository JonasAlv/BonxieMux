using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace Skua.Shared.Avalonia.Controls;

/// <summary>
/// Zoomable and click-drag pannable item preview control without scrollbars.
/// </summary>
public partial class ZoomablePreviewControl : UserControl
{
    private const double DefaultZoom = 1.0;
    private const double MinZoom = 0.5;
    private const double MaxZoom = 5.0;

    public static readonly StyledProperty<IImage?> SourceProperty =
        AvaloniaProperty.Register<ZoomablePreviewControl, IImage?>(nameof(Source));

    private readonly ScaleTransform _scaleTransform = new(DefaultZoom, DefaultZoom);
    private readonly TranslateTransform _translateTransform = new(0, 0);
    private double _zoom = DefaultZoom;
    private bool _isDragging;
    private Point _dragStart;
    private double _panStartX;
    private double _panStartY;

    public ZoomablePreviewControl()
    {
        InitializeComponent();
        PreviewImage.RenderTransform = new TransformGroup
        {
            Children = { _scaleTransform, _translateTransform }
        };
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    public IImage? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    /// <summary>
    /// Updates the displayed image frame without resetting zoom or pan (used for animated loops).
    /// </summary>
    public void SetFrameWithoutReset(IImage? img)
    {
        PreviewImage.Source = img;
        PlaceholderIcon.IsVisible = img is null;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceProperty)
        {
            IImage? img = change.GetNewValue<IImage?>();
            PreviewImage.Source = img;
            PlaceholderIcon.IsVisible = img is null;
            SetZoom(DefaultZoom);
            ResetPan();
        }
    }

    private void ResetPan()
    {
        _translateTransform.X = 0;
        _translateTransform.Y = 0;
    }

    private void SetZoom(double nextZoom)
    {
        _zoom = Math.Clamp(nextZoom, MinZoom, MaxZoom);
        _scaleTransform.ScaleX = _zoom;
        _scaleTransform.ScaleY = _zoom;
    }

    private void ZoomIn_Click(object? sender, RoutedEventArgs e) => SetZoom(_zoom + 0.25);

    private void ZoomOut_Click(object? sender, RoutedEventArgs e) => SetZoom(_zoom - 0.25);

    private void ResetZoom_Click(object? sender, RoutedEventArgs e)
    {
        SetZoom(DefaultZoom);
        ResetPan();
    }

    private void PreviewHost_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (PreviewImage.Source is null)
            return;

        double step = e.Delta.Y > 0 ? 0.2 : -0.2;
        SetZoom(_zoom + step);
        e.Handled = true;
    }

    private void PreviewHost_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (PreviewImage.Source is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (e.ClickCount == 2)
        {
            SetZoom(DefaultZoom);
            ResetPan();
            e.Handled = true;
            return;
        }

        _isDragging = true;
        _dragStart = e.GetPosition(PreviewHost);
        _panStartX = _translateTransform.X;
        _panStartY = _translateTransform.Y;
        e.Pointer.Capture(PreviewHost);
        e.Handled = true;
    }

    private void PreviewHost_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isDragging)
            return;

        Point current = e.GetPosition(PreviewHost);
        _translateTransform.X = _panStartX + (current.X - _dragStart.X);
        _translateTransform.Y = _panStartY + (current.Y - _dragStart.Y);
        e.Handled = true;
    }

    private void PreviewHost_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDragging)
            return;

        _isDragging = false;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void PreviewHost_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _isDragging = false;
    }
}
