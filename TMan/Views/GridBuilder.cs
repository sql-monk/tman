using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;

namespace TMan.Views;

public enum Col { Text, Num, NumBlank, Percent, PercentBlank, Bytes, BytesBlank, Rate, CpuTime, Date, Status }

/// <summary>Builds DataGrid columns from a compact description and adds a header "column chooser" menu.</summary>
public static class GridBuilder
{
    public static DataGridColumn Add(DataGrid grid, string header, string path, Col kind = Col.Text,
        bool visible = true, double width = double.NaN, string? heat = null)
    {
        var app = Application.Current;
        var binding = new Binding(path) { Mode = BindingMode.OneWay };
        bool numeric = kind is not (Col.Text or Col.Status or Col.Date);
        switch (kind)
        {
            case Col.Num: binding.Converter = (IValueConverter)app.FindResource("Number"); break;
            case Col.NumBlank: binding.Converter = (IValueConverter)app.FindResource("Number"); binding.ConverterParameter = "blank0"; break;
            case Col.Percent: binding.Converter = (IValueConverter)app.FindResource("Percent"); break;
            case Col.PercentBlank: binding.Converter = (IValueConverter)app.FindResource("Percent"); binding.ConverterParameter = "blank0"; break;
            case Col.Bytes: binding.Converter = (IValueConverter)app.FindResource("Bytes"); break;
            case Col.BytesBlank: binding.Converter = (IValueConverter)app.FindResource("Bytes"); binding.ConverterParameter = "blank0"; break;
            case Col.Rate: binding.Converter = (IValueConverter)app.FindResource("Rate"); binding.ConverterParameter = "blank0"; break;
            case Col.CpuTime: binding.Converter = (IValueConverter)app.FindResource("CpuTime"); break;
            case Col.Date: binding.Converter = (IValueConverter)app.FindResource("Date"); break;
        }

        var elementStyle = new Style(typeof(TextBlock), (Style)app.FindResource(numeric ? "NumCell" : "TextCell"));
        if (kind == Col.Status)
        {
            elementStyle.Setters.Add(new Setter(TextBlock.ForegroundProperty,
                new Binding(path) { Converter = (IValueConverter)app.FindResource("StatusBrush") }));
            // On the selected (accent-coloured) row use the row's own text colour.
            var selected = new DataTrigger
            {
                Binding = new Binding(nameof(DataGridRow.IsSelected)) { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(DataGridRow), 1) },
                Value = true
            };
            selected.Setters.Add(new Setter(TextBlock.ForegroundProperty,
                new Binding(nameof(Control.Foreground)) { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(DataGridRow), 1) }));
            elementStyle.Triggers.Add(selected);
        }

        var col = new DataGridTextColumn
        {
            Header = header,
            Binding = binding,
            SortMemberPath = path,
            ElementStyle = elementStyle,
            Visibility = visible ? Visibility.Visible : Visibility.Collapsed,
            Width = double.IsNaN(width) ? (numeric ? new DataGridLength(90) : DataGridLength.Auto) : new DataGridLength(width),
        };
        if (numeric) col.HeaderStyle = RightHeaderStyle();
        if (heat != null)
        {
            // Heat colour is painted by the cell's TextBlock (stretched to fill the cell), so the theme's
            // cell template stays untouched; on the selected row the heat is switched off.
            elementStyle.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch));
            elementStyle.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Stretch));
            elementStyle.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
            elementStyle.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(4, 7, 8, 0)));
            elementStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0)));
            elementStyle.Setters.Add(new Setter(TextBlock.BackgroundProperty,
                new Binding(path) { Converter = (IValueConverter)app.FindResource("Heat"), ConverterParameter = heat }));
            var selected = new DataTrigger
            {
                Binding = new Binding(nameof(DataGridRow.IsSelected)) { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(DataGridRow), 1) },
                Value = true
            };
            selected.Setters.Add(new Setter(TextBlock.BackgroundProperty, System.Windows.Media.Brushes.Transparent));
            elementStyle.Triggers.Add(selected);
        }
        grid.Columns.Add(col);
        return col;
    }

    private static Style? _rightHeader;

    private static Style RightHeaderStyle()
    {
        if (_rightHeader != null) return _rightHeader;
        _rightHeader = new Style(typeof(DataGridColumnHeader), (Style)Application.Current.FindResource(typeof(DataGridColumnHeader)));
        _rightHeader.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Right));
        return _rightHeader;
    }

    /// <summary>Right-click on any column header shows a checklist of all columns.</summary>
    public static void AttachColumnChooser(DataGrid grid)
    {
        var menu = new ContextMenu();
        menu.Opened += (_, _) =>
        {
            menu.Items.Clear();
            foreach (var col in grid.Columns)
            {
                if (col.Header is not string h || string.IsNullOrEmpty(h)) continue;
                var item = new MenuItem
                {
                    Header = h,
                    IsCheckable = true,
                    IsChecked = col.Visibility == Visibility.Visible,
                    StaysOpenOnClick = true
                };
                var c = col;
                item.Click += (_, _) => c.Visibility = item.IsChecked ? Visibility.Visible : Visibility.Collapsed;
                menu.Items.Add(item);
            }
        };
        foreach (var col in grid.Columns)
        {
            var baseStyle = col.HeaderStyle ?? (Style)Application.Current.FindResource(typeof(DataGridColumnHeader));
            var style = new Style(typeof(DataGridColumnHeader), baseStyle);
            style.Setters.Add(new Setter(FrameworkElement.ContextMenuProperty, menu));
            col.HeaderStyle = style;
        }
    }
}
