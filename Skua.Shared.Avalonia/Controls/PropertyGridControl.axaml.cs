using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Skua.Shared.Avalonia.Controls.Shell;
using Skua.Shared.Avalonia.Services;
using Skua.Shared.Avalonia.Theming;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Skua.Shared.Avalonia.Controls;

public class PropertyItemRow
{
    public string Name { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Category { get; set; } = "General";
    public bool IsCollection { get; set; }
    public bool IsNotCollection => !IsCollection;
    public IReadOnlyList<object> CollectionItems { get; set; } = Array.Empty<object>();
}

public partial class PropertyGridControl : UserControl
{
    public static readonly StyledProperty<object?> SelectedObjectProperty =
        AvaloniaProperty.Register<PropertyGridControl, object?>(nameof(SelectedObject));

    public object? SelectedObject
    {
        get => GetValue(SelectedObjectProperty);
        set => SetValue(SelectedObjectProperty, value);
    }

    private readonly ObservableCollection<PropertyItemRow> _properties = new();

    public PropertyGridControl()
    {
        InitializeComponent();
        PropertiesItemsControl.ItemsSource = _properties;
        UpdateVisibility();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == SelectedObjectProperty)
            RebuildProperties();
    }

    private void RebuildProperties()
    {
        _properties.Clear();
        foreach (PropertyItemRow row in ObjectPropertyInspector.Inspect(SelectedObject))
            _properties.Add(row);

        UpdateVisibility();
    }

    private void OpenCollection_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: PropertyItemRow row } || row.CollectionItems.Count == 0)
            return;

        double itemPadV = UiTokens.GetDouble(UiTokens.UiGap2xs, 2);
        double itemPadH = UiTokens.GetDouble(UiTokens.UiGapSm, 6);

        ListBox entriesList = new()
        {
            ItemsSource = row.CollectionItems,
            SelectedIndex = 0,
            ItemTemplate = new FuncDataTemplate<object>((item, _) =>
                new TextBlock
                {
                    Text = ObjectPropertyInspector.FormatCollectionEntry(item),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(itemPadH, itemPadV)
                })
        };

        PropertyGridControl selectedItemProperties = new()
        {
            SelectedObject = entriesList.SelectedItem
        };
        entriesList.SelectionChanged += (_, _) =>
            selectedItemProperties.SelectedObject = entriesList.SelectedItem;

        Grid content = new()
        {
            ColumnDefinitions = new ColumnDefinitions("*,5,*")
        };

        Grid.SetColumn(entriesList, 0);
        GridSplitter splitter = new()
        {
            Width = 5,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(selectedItemProperties, 2);

        content.Children.Add(entriesList);
        content.Children.Add(splitter);
        content.Children.Add(selectedItemProperties);

        ModalDialogWindow dialog = new($"{row.Name} - Collection Viewer", 700)
        {
            SizeToContent = SizeToContent.Manual,
            Height = 500,
            CanResize = true
        };
        dialog.SetBody(content);
        dialog.AddButton("Close", () => dialog.Close(), isPrimary: true, isDefault: true, isCancel: true);

        WindowPlacementHelper.CenterOnActiveScreen(dialog);
        if (TopLevel.GetTopLevel(this) is Window owner)
            _ = dialog.ShowDialog(owner);
        else
            dialog.Show();
    }

    private void UpdateVisibility()
    {
        bool hasProps = _properties.Count > 0;
        EmptyTextBlock.IsVisible = !hasProps;
        ContentScrollViewer.IsVisible = hasProps;
    }
}
