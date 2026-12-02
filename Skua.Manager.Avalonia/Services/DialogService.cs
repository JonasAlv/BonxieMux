using Avalonia;
using Avalonia.Controls;
using Skua.Core.Interfaces;
using Skua.Manager.Avalonia.ViewModels;
using Skua.Shared.Avalonia.Controls.Shell;
using Skua.Shared.Avalonia.Services;
using System;

namespace Skua.Manager.Avalonia.Services;

public class DialogService : DialogServiceBase
{
    private readonly IDispatcherService _dispatcherService;
    private readonly Func<bool> _isManagerVisible;

    public DialogService(IDispatcherService dispatcherService, Func<bool>? isManagerVisible = null)
    {
        _dispatcherService = dispatcherService;
        _isManagerVisible = isManagerVisible ?? (() => false);
    }

    public override void ShowMessageBox(string message, string caption)
    {
        _dispatcherService.Invoke(() =>
        {
            if (message.Length <= 140 && !message.Contains('\n') && ToastHost.Current is { } toasts && _isManagerVisible())
            {
                toasts.Push(message);
                return;
            }
            _ = ShowButtonsDialog(caption, message, ["OK"]);
        });
    }

    protected override bool? ShowAppSpecificDialog(object viewModel, string title) => viewModel switch
    {
        AccountEditorViewModel accountEditor => ShowAccountEditorDialog(accountEditor, title),
        ListSelectionDialogViewModel listSelection => ShowListSelectionDialog(listSelection, title),
        JobEditorDialogViewModel jobEditor => ShowJobEditorDialog(jobEditor, title),
        _ => null
    };

    private static bool? ShowJobEditorDialog(JobEditorDialogViewModel vm, string title)
    {
        ModalDialogWindow dialog = CreateModalDialog(title, 640);
        dialog.SizeToContent = SizeToContent.Manual;
        dialog.Height = 720;
        dialog.CanResize = true;

        vm.CloseAction = () => dialog.Close();
        dialog.Closed += (_, _) => vm.Cleanup();

        dialog.SetBody(new ContentControl { Content = vm }, new Thickness(0));
        Show(dialog);
        return vm.DialogResult;
    }

    private static bool? ShowAccountEditorDialog(AccountEditorViewModel vm, string title)
    {
        ModalDialogWindow dialog = CreateModalDialog(title, 440);
        bool? result = null;
        dialog.AddButton("Cancel", () => { result = false; dialog.Close(); }, isCancel: true);
        dialog.AddButton("Save", () => { result = true; dialog.Close(); }, isPrimary: true, isDefault: true);
        dialog.SetBody(new ContentControl { Content = vm });
        Show(dialog);
        return result;
    }

    private static bool? ShowListSelectionDialog(ListSelectionDialogViewModel vm, string title)
    {
        ModalDialogWindow dialog = CreateModalDialog(title);
        bool? result = null;
        dialog.AddButton("Cancel", () => { result = false; dialog.Close(); }, isCancel: true);
        dialog.AddButton("OK", () =>
        {
            result = vm.SelectedOption != null;
            dialog.Close();
        }, isPrimary: true, isDefault: true);
        dialog.SetBody(new ContentControl { Content = vm });
        Show(dialog);
        return result;
    }
}
