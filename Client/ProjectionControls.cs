using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Worship;

public sealed partial class Stage
{
    private static Control Labeled(string label, Control field) =>
        new StackPanel { Spacing = 5, Children = { Text(label, 14, bold: true), field } };

    private static Grid Pair(Control first, Control second) =>
        Layout("Auto", "*,14,*", (first, 0, 0), (second, 0, 2));

    private static ComboBox Choice(string label, string[] items, int index, Action<int> changed)
    {
        var field = new ComboBox { ItemsSource = items, SelectedIndex = index, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(field, label);
        field.SelectionChanged += (_, _) => { if (field.SelectedIndex >= 0) { changed(field.SelectedIndex); } };
        return field;
    }

    private static CheckBox Toggle(string label, bool value, Action<bool> changed)
    {
        var field = new CheckBox { Content = label, IsChecked = value };
        AutomationProperties.SetName(field, label);
        field.IsCheckedChanged += (_, _) => changed(field.IsChecked == true);
        return field;
    }

    private static Control Adjust(string label, int value, int min, int max, Action<int> changed, string suffix = "")
    {
        var field = new Slider
        {
            Minimum = min,
            Maximum = max,
            Value = value,
            TickFrequency = 1,
            IsSnapToTickEnabled = true,
            SmallChange = 1,
            LargeChange = 5,
            MinWidth = 50
        };
        AutomationProperties.SetName(field, label);
        var reading = Text(value + suffix, 14, "#08786E", true);
        reading.HorizontalAlignment = HorizontalAlignment.Right;
        field.ValueChanged += (_, _) =>
        {
            int n = (int)Math.Round(field.Value);
            reading.Text = n + suffix;
            changed(n);
        };
        var heading = Layout("Auto", "*,Auto", (Text(label, 14, bold: true), 0, 0), (reading, 0, 1));
        return new StackPanel { Children = { heading, field } };
    }

    private static Control Colour(string name, string value, Action<string> changed)
    {
        var field = new TextBox { Text = value, MaxLength = ProjectionStyle.HexColorLength, MinWidth = 94 };
        AutomationProperties.SetName(field, name);
        var chip = new Border
        {
            Background = Brush.Parse(value),
            CornerRadius = new(6),
            Height = 28,
            Width = 28,
            BorderThickness = new(1),
            BorderBrush = Brush.Parse("#C4D1DF")
        };
        field.TextChanging += (_, _) =>
        {
            var code = "#" + (field.Text ?? "").TrimStart('#');
            if (code.Length == ProjectionStyle.HexColorLength && code.Skip(1).All(char.IsAsciiHexDigit))
            {
                chip.Background = Brush.Parse(code);
                changed(code);
            }
        };
        field.LostFocus += (_, _) => field.Text = chip.Background is ISolidColorBrush b ? $"#{b.Color.R:X2}{b.Color.G:X2}{b.Color.B:X2}" : value;
        var swatches = Row();
        foreach (var color in new[] { "#FFFFFF", "#FCE899", "#68E2CE", "#9DC7FF", "#10243C", "#000000" })
        {
            var btn = Btn("", () => field.Text = color, name + " " + color, light: true);
            btn.Padding = new(3);
            btn.MinHeight = btn.MinWidth = 30;
            btn.Content = new Border
            {
                Background = Brush.Parse(color),
                Width = 20,
                Height = 20,
                CornerRadius = new(10),
                BorderBrush = Brush.Parse("#40000000"),
                BorderThickness = new(1)
            };
            swatches.Children.Add(btn);
        }

        return Labeled(name, Layout("Auto", "32,8,104,12,*", (chip, 0, 0), (field, 0, 2), (swatches, 0, 4)));
    }
}
