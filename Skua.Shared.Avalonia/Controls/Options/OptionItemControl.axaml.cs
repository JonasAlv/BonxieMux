using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using System;
using System.ComponentModel;
using System.Linq;
using Skua.Shared.Avalonia.Controls.Icons;
using Skua.Shared.Avalonia.Theming;
using Skua.Shared.Avalonia.ViewModels.Options;

namespace Skua.Shared.Avalonia.Controls.Options;

public partial class OptionItemControl : UserControl
{
    private static double StandardOptionHeight => UiTokens.GetDouble(UiTokens.UiControlHeight, 32);
    private const double NumberFieldWidth = 124;

    public static readonly StyledProperty<bool> CompactTextProperty =
        AvaloniaProperty.Register<OptionItemControl, bool>(nameof(CompactText), defaultValue: true);

    public bool CompactText
    {
        get => GetValue(CompactTextProperty);
        set => SetValue(CompactTextProperty, value);
    }

    public OptionItemControl()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => RebuildContent();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CompactTextProperty)
            RebuildContent();
    }

    private void RebuildContent()
    {
        if (DataContext is not DisplayOptionItemViewModelBase vm)
        {
            OptionHost.Content = null;
            return;
        }

        OptionHost.Content = CreateDefaultContent(vm, CompactText);
    }

    public static Control CreateDefaultContent(DisplayOptionItemViewModelBase vm, bool compactText = false)
    {
        if (vm is CBOBoolChoiceOptionItemViewModel boolChoiceVm)
            return BuildCBOBoolChoiceItem(boolChoiceVm, compactText);

        if (vm is CBOChoiceOptionItemViewModel choiceVm)
            return BuildCBOChoiceItem(choiceVm, compactText);

        if (vm.DisplayType == typeof(bool))
            return BuildBooleanItem(vm, compactText);

        if (vm.DisplayType == typeof(string))
            return BuildTextItem(vm, compactText);

        if (IsNumericDisplayType(vm.DisplayType))
            return BuildNumberItem(vm, compactText);

        return BuildActionItem(vm, compactText);
    }

    private static Control BuildLabel(DisplayOptionItemViewModelBase vm, bool compactText = false)
    {
        StackPanel label = new() { Spacing = UiTokens.GetDouble(UiTokens.UiGap2xs, 2), VerticalAlignment = VerticalAlignment.Center };

        StackPanel titleLine = new() { Orientation = Orientation.Horizontal, Spacing = UiTokens.GetDouble(UiTokens.UiGapSm, 6) };
        titleLine.Children.Add(new TextBlock { Text = vm.Content, Classes = { "option-title" } });
        if (vm.RequiresRestart)
        {
            Border chip = new() { Classes = { "chip", "warning" }, Child = new TextBlock { Text = "restart" } };
            ToolTip.SetTip(chip, "Takes effect after a restart");
            titleLine.Children.Add(chip);
        }
        label.Children.Add(titleLine);

        if (!compactText && !string.IsNullOrWhiteSpace(vm.Description) && vm.Description != vm.Content)
            label.Children.Add(new TextBlock { Text = vm.Description, Classes = { "option-description" } });

        return label;
    }

    private static Grid BuildRow(DisplayOptionItemViewModelBase vm, Control control, bool compactText = false)
    {
        Grid grid = new()
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = UiTokens.GetDouble(UiTokens.UiGapLg, 12),
            Background = global::Avalonia.Media.Brushes.Transparent
        };
        Control label = BuildLabel(vm, compactText);
        grid.Children.Add(label);
        control.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(control);
        Grid.SetColumn(control, 1);

        if (compactText && !string.IsNullOrWhiteSpace(vm.Description) && vm.Description != vm.Content)
        {
            ToolTip.SetTip(grid, vm.Description);
            if (ToolTip.GetTip(control) is null)
                ToolTip.SetTip(control, vm.Description);
        }

        return grid;
    }

    private static Control BuildCBOBoolChoiceItem(CBOBoolChoiceOptionItemViewModel vm, bool compactText = false)
    {
        ToggleButton firstButton = new()
        {
            Content = vm.FirstChoice,
            Classes = { "option-chip" },
            Height = StandardOptionHeight
        };

        ToggleButton secondButton = new()
        {
            Content = vm.SecondChoice,
            Classes = { "option-chip" },
            Height = StandardOptionHeight
        };

        void SyncChoice()
        {
            bool first = vm.Value is true;
            firstButton.IsChecked = first;
            secondButton.IsChecked = !first;
        }
        void OnVmPropertyChanged(object? _, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(DisplayOptionItemViewModelBase.Value))
                return;

            if (global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
                SyncChoice();
            else
                global::Avalonia.Threading.Dispatcher.UIThread.Post(SyncChoice);
        }
        SyncChoice();
        firstButton.Click += (_, _) => { vm.Value = true; SyncChoice(); };
        secondButton.Click += (_, _) => { vm.Value = false; SyncChoice(); };

        StackPanel choices = new()
        {
            Orientation = Orientation.Horizontal,
            Spacing = UiTokens.GetDouble(UiTokens.UiGapXs, 4)
        };
        choices.AttachedToVisualTree += (_, _) =>
        {
            vm.PropertyChanged -= OnVmPropertyChanged;
            vm.PropertyChanged += OnVmPropertyChanged;
            SyncChoice();
        };
        choices.DetachedFromVisualTree += (_, _) => vm.PropertyChanged -= OnVmPropertyChanged;
        choices.Children.Add(firstButton);
        choices.Children.Add(secondButton);
        return BuildRow(vm, choices, compactText);
    }

    private static Control BuildCBOChoiceItem(CBOChoiceOptionItemViewModel vm, bool compactText = false)
    {
        ComboBox comboBox = new()
        {
            ItemsSource = vm.Options,
            Width = 160,
            Height = StandardOptionHeight
        };
        comboBox[!SelectingItemsControl.SelectedIndexProperty] = new Binding(nameof(DisplayOptionItemViewModelBase.Value))
        {
            Source = vm,
            Mode = BindingMode.TwoWay
        };

        return BuildRow(vm, comboBox, compactText);
    }

    public static TextBox CreateBoundTextBox(DisplayOptionItemViewModelBase vm, bool numericOnly = false)
    {
        TextBox textBox = new();
        BindValue(textBox, vm);

        if (numericOnly)
        {
            textBox.TextInput += (_, e) =>
            {
                if (!char.IsDigit(e.Text?[0] ?? '\0'))
                    e.Handled = true;
            };
            textBox.TextChanged += (_, _) =>
            {
                string original = textBox.Text ?? string.Empty;
                string sanitized = SanitizeDigits(original);
                if (!string.Equals(original, sanitized, StringComparison.Ordinal))
                {
                    textBox.Text = sanitized;
                    textBox.CaretIndex = sanitized.Length;
                }
            };
        }

        return textBox;
    }

    public static Button CreateBoundButton(DisplayOptionItemViewModelBase vm, object? content = null)
    {
        Button button = new()
        {
            Content = content ?? vm.Content
        };
        ToolTip.SetTip(button, vm.Content);
        button.Classes.Add("skua-button");

        if (vm is CommandOptionItemViewModel commandVm)
            button.Command = commandVm.Command;

        return button;
    }

    public static ToggleSwitch CreateBoundBoolSwitch(DisplayOptionItemViewModelBase vm)
    {
        ToggleSwitch toggle = new()
        {
            OnContent = string.Empty,
            OffContent = string.Empty,
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center
        };

        bool syncingFromVm = false;
        void SyncFromVm()
        {
            bool target = vm.Value is bool value && value;
            if (toggle.IsChecked == target)
                return;

            syncingFromVm = true;
            try
            {
                toggle.IsChecked = target;
            }
            finally
            {
                syncingFromVm = false;
            }
        }

        SyncFromVm();

        System.ComponentModel.PropertyChangedEventHandler vmHandler = (_, e) =>
        {
            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(DisplayOptionItemViewModelBase.Value))
            {
                if (global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
                    SyncFromVm();
                else
                    global::Avalonia.Threading.Dispatcher.UIThread.Post(SyncFromVm);
            }
        };

        toggle.AttachedToVisualTree += (_, _) =>
        {
            vm.PropertyChanged -= vmHandler;
            vm.PropertyChanged += vmHandler;
            SyncFromVm();
        };
        toggle.DetachedFromVisualTree += (_, _) => vm.PropertyChanged -= vmHandler;

        toggle.IsCheckedChanged += (_, _) =>
        {
            if (syncingFromVm)
                return;

            bool next = toggle.IsChecked == true;
            vm.Value = next;
            if (vm is CommandOptionItemViewModel commandVm && commandVm.Command.CanExecute(next))
                commandVm.Command.Execute(next);
        };

        return toggle;
    }

    private static Control BuildBooleanItem(DisplayOptionItemViewModelBase vm, bool compactText = false)
        => BuildRow(vm, CreateBoundBoolSwitch(vm), compactText);

    private static Control BuildTextItem(DisplayOptionItemViewModelBase vm, bool compact = false)
    {
        Border field = BuildSetField(vm, numeric: false);
        if (compact)
        {
            field.Width = 160;
            return BuildRow(vm, field, compactText: true);
        }
        field.HorizontalAlignment = HorizontalAlignment.Stretch;

        StackPanel panel = new()
        {
            Margin = new Thickness(0, UiTokens.GetDouble(UiTokens.UiGap2xs, 2))
        };
        UiTokens.Bind(panel, StackPanel.SpacingProperty, UiTokens.UiGapSm);
        panel.Children.Add(BuildLabel(vm));
        panel.Children.Add(field);
        return panel;
    }

    private static Control BuildNumberItem(DisplayOptionItemViewModelBase vm, bool compactText = false)
    {
        Border field = BuildSetField(vm, numeric: true);
        field.Width = NumberFieldWidth;
        return BuildRow(vm, field, compactText);
    }

    private static Border BuildSetField(DisplayOptionItemViewModelBase vm, bool numeric)
    {
        TextBox textBox = CreateBoundTextBox(vm, numericOnly: numeric);
        textBox.Classes.Add("option-pill-input");
        if (numeric)
            textBox.TextAlignment = TextAlignment.Right;

        Button set = new() { Classes = { "option-set" }, Content = "Set" };
        ToolTip.SetTip(set, "Apply this value (Enter also applies it)");

        string Current() => vm.Value?.ToString() ?? string.Empty;
        void ShowState(bool applied)
        {
            bool pending = (textBox.Text ?? string.Empty) != Current();
            set.Classes.Set("pending", pending);
            set.Classes.Set("applied", applied && !pending);
            if (applied && !pending)
            {
                Codicon check = new() { Kind = CodiconKind.Check };
                UiTokens.Bind(check, WidthProperty, UiTokens.UiIconXs);
                UiTokens.Bind(check, HeightProperty, UiTokens.UiIconXs);
                set.Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = UiTokens.GetDouble(UiTokens.UiGapXs, 4),
                    Children =
                    {
                        check,
                        new TextBlock { Text = "Set", VerticalAlignment = VerticalAlignment.Center }
                    }
                };
            }
            else
            {
                set.Content = "Set";
            }
        }
        void Apply()
        {
            string text = textBox.Text ?? string.Empty;
            object? value = text;
            if (numeric)
            {
                try
                {
                    value = Convert.ChangeType(text, vm.DisplayType);
                }
                catch (Exception ex) when (ex is FormatException or OverflowException or InvalidCastException)
                {
                    textBox.SetCurrentValue(TextBox.TextProperty, Current());
                    ShowState(applied: false);
                    return;
                }
            }

            vm.Value = value;
            if (vm is CommandOptionItemViewModel commandVm && commandVm.Command.CanExecute(text))
                commandVm.Command.Execute(text);
            textBox.SetCurrentValue(TextBox.TextProperty, Current());
            ShowState(applied: true);
        }
        textBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Apply();
                e.Handled = true;
            }
        };
        textBox.TextChanged += (_, _) => ShowState(applied: set.Classes.Contains("applied"));
        set.Click += (_, _) => Apply();

        Grid grid = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        grid.Children.Add(textBox);
        if (!string.IsNullOrWhiteSpace(vm.SuffixText))
        {
            TextBlock suffix = new()
            {
                Text = vm.SuffixText,
                Classes = { "option-pill-suffix" },
                Margin = new Thickness(0, 0, UiTokens.GetDouble(UiTokens.UiGapMd, 8), 0)
            };
            grid.Children.Add(suffix);
            Grid.SetColumn(suffix, 1);
        }
        grid.Children.Add(set);
        Grid.SetColumn(set, 2);

        return new Border { Classes = { "option-field" }, Child = grid };
    }

    private static Control BuildActionItem(DisplayOptionItemViewModelBase vm, bool compactText = false)
    {
        Button button = CreateBoundButton(vm, vm.ActionText ?? "Run");
        button.Classes.Add("small");
        button.Classes.Add("w84");
        return BuildRow(vm, button, compactText);
    }

    private static void BindValue(TextBox textBox, DisplayOptionItemViewModelBase vm)
    {
        textBox[!TextBox.TextProperty] = new Binding(nameof(DisplayOptionItemViewModelBase.Value))
        {
            Source = vm,
            Mode = BindingMode.OneWay
        };
        textBox.GotFocus += (_, _) => textBox.SelectAll();
    }

    private static bool IsNumericDisplayType(Type displayType)
    {
        return displayType == typeof(byte)
            || displayType == typeof(sbyte)
            || displayType == typeof(short)
            || displayType == typeof(ushort)
            || displayType == typeof(int)
            || displayType == typeof(uint)
            || displayType == typeof(long)
            || displayType == typeof(ulong);
    }

    private static string SanitizeDigits(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        return new string(value.Where(char.IsDigit).ToArray());
    }
}
