using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Skua.Manager.Avalonia.ViewModels;
using System;
using System.ComponentModel;

namespace Skua.Manager.Avalonia.UserControls;

public partial class ArmyQueueUserControl : UserControl
{
    private ArmyQueueViewModel? _currentVm;
    private ArmyQueueStepViewModel? _draggedStep;
    private PointerPressedEventArgs? _dragPressedArgs;
    private Point _dragStartPoint;

    public ArmyQueueUserControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object? sender, EventArgs e)
    {
        if (DataContext is ArmyQueueViewModel vm)
        {
            if (!ReferenceEquals(_currentVm, vm))
                AttachViewModel(vm);
            vm.EnsureSelection();
        }
    }

    private void OnUnloaded(object? sender, EventArgs e)
    {
        AttachViewModel(null);
        _draggedStep = null;
        _dragPressedArgs = null;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        AttachViewModel(DataContext as ArmyQueueViewModel);
        _currentVm?.EnsureSelection();
    }

    private void AttachViewModel(ArmyQueueViewModel? vm)
    {
        if (_currentVm != null)
            _currentVm.PropertyChanged -= OnViewModelPropertyChanged;

        _currentVm = vm;

        if (_currentVm != null)
            _currentVm.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnSquadTabPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_currentVm?.IsRunning == true || sender is not Control control ||
            control.DataContext is not ArmyQueueStepViewModel step ||
            !e.GetCurrentPoint(control).Properties.IsLeftButtonPressed)
            return;

        _draggedStep = step;
        _dragPressedArgs = e;
        _dragStartPoint = e.GetPosition(control);
    }

    private async void OnSquadTabPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_currentVm?.IsRunning == true || _draggedStep == null || _dragPressedArgs == null ||
            sender is not Control control ||
            !e.GetCurrentPoint(control).Properties.IsLeftButtonPressed)
            return;

        Point currentPosition = e.GetPosition(control);
        if (Math.Abs(currentPosition.X - _dragStartPoint.X) < 5 &&
            Math.Abs(currentPosition.Y - _dragStartPoint.Y) < 5)
            return;

        ArmyQueueStepViewModel step = _draggedStep;
        PointerPressedEventArgs pressedArgs = _dragPressedArgs;
        _dragPressedArgs = null;
        try
        {
            DataTransfer data = new();
            data.Add(DataTransferItem.Create(StepDragFormat, step));
            await DragDrop.DoDragDropAsync(pressedArgs, data, DragDropEffects.Move);
        }
        finally
        {
            _draggedStep = null;
        }
    }

    private static readonly DataFormat<ArmyQueueStepViewModel> StepDragFormat =
        DataFormat.CreateInProcessFormat<ArmyQueueStepViewModel>("ArmyQueueStep");

    private void OnSquadTabDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = _currentVm?.IsRunning == false &&
                        e.DataTransfer.Contains(StepDragFormat) &&
                        _draggedStep is not null
            ? DragDropEffects.Move
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnSquadTabDrop(object? sender, DragEventArgs e)
    {
        if (_currentVm?.IsRunning != false ||
            !e.DataTransfer.Contains(StepDragFormat) ||
            _draggedStep is not { } draggedStep ||
            sender is not Control control ||
            control.DataContext is not ArmyQueueStepViewModel targetStep)
            return;

        _currentVm.ReorderStep(draggedStep, targetStep);
        e.Handled = true;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ArmyQueueViewModel.ShowHelpGuide))
        {
            ContentScrollViewer?.SetValue(ScrollViewer.OffsetProperty, Vector.Zero);
        }
    }
}
