using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Worship;

public sealed partial class Stage
{
    private Control SequencePanel(Song song)
    {
        var chart = song.Chart;
        int current = -1;
        var buttons = new StackPanel { Spacing = 5 };
        for (int i = 0; i < chart.Sequence.Length; i++)
        {
            int step = i;
            string label = chart.Sections[chart.Sequence[i]].Label;
            string shortName = string.Concat(label.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w[0]));
            var jump = Btn(shortName, () => ChooseStep(step), chart.HasSequence ? $"{i + 1}. {label}" : label, light: true);
            jump.Width = 45;
            jump.Padding = new(2);
            if (shortName.Length > 3)
            {
                jump.FontSize = 11;
            }

            buttons.Children.Add(jump);
        }

        var prev = Icon("caret-up", UiStrings.PreviousSection, () => MoveSlide(-1));
        var next = Icon("caret-down", UiStrings.NextSection, () => MoveSlide(1));
        var edit = Icon("pencil-simple", UiStrings.EditSequence, () => EditSequence(song));
        edit.IsVisible = CanSetSequence(song);
        edit.Margin = new(0, 0, 0, 5);
        var scroll = Scroll(buttons);
        var panel = Layout("Auto,Auto,5,*,5,Auto", "Auto", (edit, 0, 0), (prev, 1, 0), (scroll, 3, 0), (next, 5, 0));
        panel.VerticalAlignment = VerticalAlignment.Center;
        panel.Margin = new(3, 6, 9, 6);
        AutomationProperties.SetName(panel, UiStrings.SongSequence);
        updateSequence = () =>
        {
            panel.IsVisible = CanSelectVerse;
            prev.IsEnabled = HasSlide(-1);
            next.IsEnabled = HasSlide(1);
            int active = HighlightSection ? list.Position : -1;
            if (current == active)
            {
                return;
            }

            if (current >= 0)
            {
                buttons.Children[current].Classes.Add("light");
            }

            current = active;
            if (current < 0)
            {
                return;
            }

            var button = buttons.Children[current];
            button.Classes.Remove("light");
            Dispatcher.UIThread.Post(() => button.BringIntoView(), DispatcherPriority.Loaded);
        };
        updateSequence();
        return panel;
    }

    private bool CanSetSequence(Song song) => (CanEdit || localSync != null) &&
        library.Songs.TryGetValue(song.Id, out var local) && local.Source == song.Source &&
        (cloud?.Find(song.Id) is not { } link || cloud.CanWrite && !link.NeedsReview && !link.Archived);

    private void EditSequence(Song song)
    {
        var form = SequenceForm(song.Source, UiStrings.SaveSequence, source =>
        {
            if (!CanSetSequence(song))
            {
                throw new InvalidOperationException(UiStrings.ReopenSequenceNotice);
            }

            if (source != song.Source)
            {
                SaveChart(new Song(song.Id, source) { IsPrivate = song.IsPrivate }, fromEditor: true);
            }

            CloseDialog();
        }, CloseDialog);
        Dialog(UiStrings.SongSequence, form, maxWidth: 850, scroll: false);
    }

    private static Control SequenceForm(string source, string saveLabel, Action<string> save, Action cancel)
    {
        var chart = Chart.Parse(source);
        var order = chart.HasSequence ? chart.Sequence.ToList() : new List<int>();
        var available = new StackPanel { Spacing = 6 };
        var steps = new StackPanel { Spacing = 5 };
        var count = Text("", 14, "#536C84");
        var feedback = Explanation("");
        feedback.Foreground = Brush.Parse("#A0000B");
        var clear = Btn(UiStrings.Clear, null, UiStrings.ClearSequence, light: true);
        clear.Click += (_, _) => { order.Clear(); Refresh(); };
        var reset = Btn(UiStrings.WrittenOrder, () =>
        {
            order.Clear();
            order.AddRange(Enumerable.Range(0, chart.Sections.Length));
            Refresh();
        }, UiStrings.UseWrittenOrder, light: true);
        void Refresh(int reveal = -1)
        {
            feedback.Text = "";
            clear.IsEnabled = order.Count > 0;
            count.Text = order.Count == 0 ? UiStrings.WrittenOrder : string.Format(UiStrings.StepCountFormat, order.Count);
            steps.Children.Clear();
            if (order.Count == 0)
            {
                steps.Children.Add(new Border
                {
                    Background = Brush.Parse("#F2F7FA"),
                    Padding = new(15),
                    CornerRadius = new(9),
                    Child = Explanation(UiStrings.SequenceHint)
                });
                return;
            }

            for (int i = 0; i < order.Count; i++)
            {
                int position = i;
                string name = chart.Sections[order[i]].Label;
                void Move(int by)
                {
                    int to = position + by;
                    (order[position], order[to]) = (order[to], order[position]);
                    Refresh(to);
                }

                var controls = Row(Icon("arrow-up", UiStrings.MoveUp + " " + (i + 1), () => Move(-1), i > 0),
                    Icon("arrow-down", UiStrings.MoveDown + " " + (i + 1), () => Move(1), i + 1 < order.Count),
                    Icon("x", UiStrings.Remove + " " + (i + 1), () => { order.RemoveAt(position); Refresh(Math.Min(position, order.Count - 1)); }));
                var item = Layout("Auto", "32,*,Auto", (Text($"{i + 1}", 14, "#08786E", true), 0, 0), (Text(name, 15, bold: true), 0, 1), (controls, 0, 2));
                steps.Children.Add(new Border
                {
                    Padding = new(9, 4),
                    Background = Brush.Parse(i == reveal ? "#DDF6F0" : "#F4F8FB"),
                    CornerRadius = new(9),
                    Child = item
                });
            }

            if (reveal >= 0)
            {
                var row = steps.Children[reveal];
                Dispatcher.UIThread.Post(() => row.BringIntoView(), DispatcherPriority.Loaded);
            }
        }

        for (int i = 0; i < chart.Sections.Length; i++)
        {
            int index = i;
            var section = chart.Sections[i];
            var add = Btn(section.Label, () =>
            {
                if (order.Count >= SongSequence.Limit)
                {
                    feedback.Text = string.Format(UiStrings.StepLimitFormat, SongSequence.Limit);
                    return;
                }

                order.Add(index);
                Refresh(order.Count - 1);
            }, UiStrings.Append + " " + section.Label, light: true);
            var preview = section.Lyrics.Split('\n')[0];
            if (preview.Length == 0)
            {
                preview = section.Lines.FirstOrDefault() ?? "";
            }

            add.Content = Layout("Auto", "*,26", (new StackPanel
            {
                Spacing = 2,
                Children =
            {
                Text(section.Label,15,bold:true),Text(preview,13,"#536C84")
            }
            }, 0, 0), (Glyph("plus", 18, "#08786E"), 0, 1));
            add.HorizontalContentAlignment = add.HorizontalAlignment = HorizontalAlignment.Stretch;
            available.Children.Add(add);
        }

        Refresh();
        var title = Text(chart.Title, 19, bold: true);
        var header = Layout("Auto,16,Auto", "*,20,1.25*", (title, 0, 0),
            (Text(UiStrings.Sections, 16, bold: true), 2, 0),
            (Layout("Auto", "*,Auto", (Text(UiStrings.Sequence, 16, bold: true), 0, 0), (count, 0, 1)), 2, 2));
        Grid.SetColumnSpan(title, 3);
        var confirm = Btn(saveLabel, () =>
        {
            try
            {
                save(SongSequence.Write(source, chart.Sections.Length, order));
            }
            catch (Exception ex) { feedback.Text = ex.Message; }
        }, icon: "check");
        var footer = Layout("Auto", "Auto,*,Auto", (Row(reset, clear), 0, 0), (Row(Btn(UiStrings.Cancel, cancel, light: true), confirm), 0, 2));
        var content = Layout("Auto,10,*,Auto,16,Auto", "*,20,1.25*", (header, 0, 0), (Scroll(available), 2, 0),
            (Scroll(steps), 2, 2), (feedback, 3, 0), (footer, 5, 0));
        foreach (var row in new Control[] { header, feedback, footer })
        {
            Grid.SetColumnSpan(row, 3);
        }

        content.MaxWidth = 920;
        content.MaxHeight = 680;
        return content;
    }
}
