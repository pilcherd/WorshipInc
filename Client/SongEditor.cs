using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Worship;

public sealed partial class Stage
{
    private void Editor(Song? song, Song? draft = null)
    {
        var link = song == null ? null : cloud?.Find(song.Id);
        if (song != null && link != null && (cloud?.CanWrite != true || link.NeedsReview))
        {
            SongOptions(song);
            return;
        }

        CloseDialog();
        var privacy = new CheckBox
        {
            Content = UiStrings.Private,
            IsChecked = (song ?? draft)?.IsPrivate == true,
            IsVisible = link == null,
            IsEnabled = !Online || song == null
        };
        AutomationProperties.SetName(privacy, UiStrings.Private);
        HoverHint.SetTip(privacy, privacy.IsEnabled ? UiStrings.PrivateSongHint
            : UiStrings.LeaveGroupBeforeChangingPrivacy);
        var summary = song == null ? null : Text(PlaySummary(song.Id), 13, "#536C84");
        var editor = new SongEditor(song?.Source, CloseDialog, (source, add) =>
        {
            if (song != null && library.Songs.TryGetValue(song.Id, out var latest) && latest.Source != song.Source)
            {
                throw new InvalidOperationException(UiStrings.LibraryChangedNotice);
            }

            var chart = new Song(song?.Id ?? Guid.NewGuid(), source) { IsPrivate = privacy.IsChecked == true };
            if (add && Online && chart.IsPrivate)
            {
                throw new InvalidOperationException(UiStrings.SavePrivatelyHint);
            }

            SaveChart(chart, fromEditor: true);
            CloseDialog();
            if (add)
            {
                ModifyPlaylist(PlaylistAction.Add, chart);
            }
            else if (song == null)
            {
                LibraryDialog();
            }
        }, link != null, privacy, true, Online, draft?.Source, summary, library.ShowSequence);
        if (song != null && summary != null)
        {
            refreshBrowser = () => summary.Text = PlaySummary(song.Id);
            dialogCleanup = () => refreshBrowser = null;
        }

        modal.Child = new Border
        {
            Background = Brushes.White,
            CornerRadius = new(10),
            Padding = new(16, 12),
            Margin = new(8),
            Child = editor
        };
        modal.IsVisible = true;
        surface.IsEnabled = false;
    }

    private sealed class SongEditor : Grid
    {
        private const string Template = "{title: }\n{author: }\n{copyright: }\n{key: C}\n\n{start_of_verse: Verse 1}\n\n{end_of_verse}\n\n{start_of_chorus: Chorus}\n\n{end_of_chorus}";
        private readonly List<string> lines = [];
        private readonly string newline;
        private readonly Stack<string> undo = new(), redo = new();
        private readonly Button back, forward, mode, section;
        private readonly Border metadata = new();
        private readonly ScrollViewer page = new();
        private readonly TextBox source = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontSize = 16 };
        private readonly TextBlock hint = Text(UiStrings.ChordEditingHint, 14, "#405A73");
        private readonly TextBox chord = new() { Watermark = UiStrings.Chord, Width = 105, FontSize = 17 };
        private readonly StackPanel editing;
        private readonly Border bar = new();
        private readonly TextBlock problem = Text("", 14, "#AE1220");
        private readonly Grid body = new();
        private LyricRow? selection;
        private bool raw, loading, settingChord;
        private Action? cancelSequence;

        public bool CancelSequence()
        {
            if (cancelSequence == null)
            {
                return false;
            }

            cancelSequence();
            return true;
        }

        private int lastField = -1;

        private string ContentText => string.Join(newline, lines);

        private record Block(int Header, string Tag, string Label)
        {
            public readonly List<int> Rows = [];
            public int End;
        }

        public SongEditor(string? initial, Action cancel, Action<string, bool> save, bool shared,
            CheckBox privacy, bool canAdd, bool online, string? draft, TextBlock? info, bool showSequence)
        {
            newline = (initial ?? draft)?.Contains("\r\n") == true ? "\r\n" : "\n";
            back = Icon("arrow-u-up-left", UiStrings.Undo, () => Restore(undo, redo));
            forward = Icon("arrow-u-up-right", UiStrings.Redo, () => Restore(redo, undo));
            mode = Btn("ChordPro", () => { raw = !raw; Render(); }, light: true);
            section = Btn(UiStrings.Section, null, UiStrings.AddSection, icon: "plus");
            Menu(section, AddSection);
            var tools = Row(privacy, back, forward, section, mode);
            var title = Text(initial == null ? UiStrings.NewSong : UiStrings.EditSong, 22, bold: true);
            var header = Layout("Auto,Auto,Auto", "*,Auto", (title, 0, 0), (metadata, 0, 0), (tools, 0, 1));
            if (info != null)
            {
                info.Margin = new(0, 5, 0, 0);
                Grid.SetRow(info, 2);
                Grid.SetColumnSpan(info, 2);
                header.Children.Add(info);
            }

            metadata.Margin = new(0, 0, 12, 0);
            header.Margin = new(0, 0, 0, 8);
            var exit = Row(Btn(UiStrings.CancelEdit, cancel, light: true), Btn(shared ? UiStrings.SaveShared : UiStrings.Save, () => Save(false), UiStrings.SaveToLibrary, icon: "floppy-disk"));
            if (initial == null && canAdd)
            {
                var add = Btn(UiStrings.SaveAndAddToPlaylist, () => Save(true));
                add.IsEnabled = !online || privacy.IsChecked != true;
                privacy.IsCheckedChanged += (_, _) => add.IsEnabled = !online || privacy.IsChecked != true;
                exit.Children.Add(add);
            }

            void Save(bool add)
            {
                try
                {
                    save(ContentText, add);
                }
                catch (Exception ex) { problem.Text = ex.Message; }
            }

            AutomationProperties.SetName(chord, UiStrings.ChordName);
            editing = Row(Text(UiStrings.Chord, 15, bold: true), chord, Icon("arrow-left", UiStrings.MoveChordLeft, () => selection?.Nudge(-1)),
                Icon("arrow-right", UiStrings.MoveChordRight, () => selection?.Nudge(1)),
                Icon("trash", UiStrings.RemoveChord, () => selection?.RemoveChord()), Btn(UiStrings.Done, () => Select(null), icon: "check"));
            chord.TextChanging += (_, _) =>
            {
                if (settingChord || selection == null)
                {
                    return;
                }

                var name = chord.Text?.Trim() ?? "";
                if (name.Length > 0 && !name.Contains('[') && !name.Contains(']'))
                {
                    selection.Rename(name);
                }
            };
            chord.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Select(null); e.Handled = true; } };
            hint.TextWrapping = TextWrapping.Wrap;
            bar.Child = hint;
            bar.MinHeight = 42;
            problem.TextWrapping = TextWrapping.Wrap;
            problem.Margin = new(0, 0, 8, 0);
            var footer = Layout("Auto,Auto", "*,Auto", (bar, 0, 0), (exit, 0, 1), (problem, 1, 0));
            Grid.SetColumnSpan(problem, 2);
            footer.Margin = new(0, 6, 0, 0);
            var grid = Layout("Auto,*,Auto", "*", (header, 0, 0), (body, 1, 0), (footer, 2, 0));
            Children.Add(grid);
            if (showSequence)
            {
                tools.Children.Insert(4, Btn(UiStrings.Sequence, () =>
                {
                    try
                    {
                        void Back()
                        {
                            Children.RemoveAt(1);
                            cancelSequence = null;
                            grid.IsVisible = true;
                        }

                        var form = SequenceForm(ContentText, UiStrings.ApplySequence, updated =>
                        {
                            if (updated != ContentText)
                            {
                                Remember();
                                Read(updated);
                            }

                            Back();
                            Render();
                        }, Back);
                        grid.IsVisible = false;
                        Children.Add(form);
                        cancelSequence = Back;
                    }
                    catch (InvalidDataException ex) { problem.Text = ex.Message; }
                }, light: true, icon: "playlists"));
            }

            AutomationProperties.SetName(source, UiStrings.ChordProSource);
            source.TextChanging += (_, _) =>
            {
                if (!raw || loading)
                {
                    return;
                }

                string text = source.Text ?? "";
                if (text.ReplaceLineEndings(newline) == ContentText)
                {
                    return;
                }

                Remember(0);
                Read(text);
            };
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (cancelSequence != null || (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0)
                {
                    return;
                }

                switch (e.Key)
                {
                    case Key.Z when !e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                        Restore(undo, redo);
                        break;
                    case Key.Z or Key.Y:
                        Restore(redo, undo);
                        break;
                    case Key.S:
                        Save(false);
                        break;
                    default:
                        return;
                }

                e.Handled = true;
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            void Fit()
            {
                bool compact = Bounds.Width < (showSequence ? 1190 : 1050) + (Ui.Language == "en" ? 0 : 210);
                title.IsVisible = raw || compact;
                Grid.SetRow(metadata, compact ? 1 : 0);
                Grid.SetColumnSpan(metadata, compact ? 2 : 1);
                metadata.Margin = compact ? new(0, 6, 0, 0) : new(0, 0, 12, 0);
                Grid.SetRow(exit, compact ? 1 : 0);
                Grid.SetColumnSpan(bar, compact ? 2 : 1);
                Grid.SetColumnSpan(problem, compact ? 1 : 2);
            }

            SizeChanged += (_, _) => Fit();
            metadata.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) { Fit(); } };
            page.SizeChanged += (_, e) =>
            {
                if (page.Content is SongColumns flow)
                {
                    flow.SetViewport(e.NewSize.Height - 8);
                }
            };
            Read(initial ?? draft ?? Template);
            Fit();
            Render();
        }

        private void Select(LyricRow? row)
        {
            if (selection != row)
            {
                selection?.Deselect();
            }

            selection = row;
            lastField = -1;
            if (row == null)
            {
                bar.Child = hint;
                return;
            }

            bar.Child = editing;
            settingChord = true;
            chord.Text = row.Chord;
            settingChord = false;
            chord.Focus();
            chord.SelectAll();
        }

        private void Read(string text)
        {
            lines.Clear();
            lines.AddRange(text.ReplaceLineEndings("\n").Split('\n'));
        }

        private void HistoryButtons()
        {
            back.IsEnabled = undo.Count != 0;
            forward.IsEnabled = redo.Count != 0;
        }

        private void Remember(int field = -1)
        {
            problem.Text = "";
            if (field >= 0 && field == lastField)
            {
                return;
            }

            lastField = field;
            undo.Push(ContentText);
            redo.Clear();
            HistoryButtons();
        }

        private void Restore(Stack<string> from, Stack<string> to)
        {
            if (!from.TryPop(out var previous))
            {
                return;
            }

            to.Push(ContentText);
            Read(previous);
            Render();
        }

        private static (string Tag, string Value) Directive(string raw)
        {
            string text = raw.Trim();
            if (!text.StartsWith('{') || !text.EndsWith('}'))
            {
                return ("", "");
            }

            var pair = text[1..^1].Split(':', 2, StringSplitOptions.TrimEntries);
            return (pair[0].ToLowerInvariant(), pair.ElementAtOrDefault(1) ?? "");
        }

        private static string Start(string kind) => kind switch
        {
            "Chorus" => "start_of_chorus",
            "Bridge" => "start_of_bridge",
            _ => "start_of_verse"
        };

        private static void Menu(Button trigger, Action<string> choose)
        {
            var menu = new ContextMenu();
            (string Kind, string Label)[] sections =
            [
                ("Verse", UiStrings.Verse), ("Chorus", UiStrings.Chorus),
                ("Pre-Chorus", UiStrings.PreChorus), ("Bridge", UiStrings.Bridge),
                ("Intro", UiStrings.Intro), ("Tag", UiStrings.Tag),
                ("Outro", UiStrings.Outro), ("Other", UiStrings.Other)
            ];
            foreach (var (kind, label) in sections)
            {
                var item = new MenuItem { Header = label };
                item.Click += (_, _) => choose(kind);
                menu.Items.Add(item);
            }

            trigger.ContextMenu = menu;
            trigger.Click += (_, _) => menu.Open(trigger);
        }

        private void AddSection(string kind)
        {
            Remember();
            string tag = Start(kind);
            int n = lines.Count(s => Directive(s).Tag == tag && Directive(s).Value.StartsWith(kind, StringComparison.OrdinalIgnoreCase));
            string name = kind == "Verse" || n > 0 ? $"{kind} {n + 1}" : kind;
            lines.AddRange(["", "{" + tag + ": " + name + "}", "", "{" + tag.Replace("start_", "end_") + "}"]);
            Render(lines.Count - 2);
        }

        private List<Block> Blocks()
        {
            List<Block> blocks = [];
            Block? block = null;
            void Finish(int end)
            {
                if (block == null)
                {
                    return;
                }

                block.End = end;
                blocks.Add(block);
                block = null;
            }

            for (int i = 0; i < lines.Count; i++)
            {
                var (tag, value) = Directive(lines[i]);
                if (tag.StartsWith("start_of_") || tag is "sov" or "soc" or "sob" or "comment" or "c")
                {
                    Finish(i);
                    var fallback = tag switch
                    {
                        "sov" or "start_of_verse" => UiStrings.Verse,
                        "soc" or "start_of_chorus" => UiStrings.Chorus,
                        "sob" or "start_of_bridge" => UiStrings.Bridge,
                        _ when tag.Length > 9 => char.ToUpperInvariant(tag[9]) + tag[10..].Replace('_', ' '),
                        _ => UiStrings.Section
                    };
                    block = new(i, tag, value.Length == 0 ? fallback : value);
                }
                else if (tag.StartsWith("end_of_") || tag is "eov" or "eoc" or "eob" or "chorus")
                {
                    Finish(i);
                }
                else if (tag != "" || lines[i].TrimStart().StartsWith('#'))
                {
                    continue;
                }
                else if (string.IsNullOrWhiteSpace(lines[i]) && (block == null || block.Header == -1))
                {
                    Finish(i);
                }
                else
                {
                    block ??= new(-1, "", "Part " + (blocks.Count + 1));
                    block.Rows.Add(i);
                }
            }

            Finish(lines.Count);
            if (blocks.Count == 0)
            {
                blocks.Add(new(-1, "", "Song")
                {
                    End = lines.Count
                });
            }

            return blocks;
        }

        private TextBox Field(string text, string label, Action<string> update)
        {
            var box = new TextBox { Text = text, Watermark = label, FontSize = 16 };
            AutomationProperties.SetName(box, label);
            box.TextChanging += (_, _) =>
            {
                if (!loading)
                {
                    update(box.Text ?? "");
                }
            };
            box.LostFocus += (_, _) => lastField = -1;
            return box;
        }

        private void Details()
        {
            // Keep existing directive spelling and ordering, including shorthand titles.
            var slots = new[] { "title", "copyright", "key", "author" };
            var locations = slots.Select(tag => lines.FindLastIndex(s => Directive(s).Tag == tag ||
                (tag == "title" && Directive(s).Tag == "t"))).ToArray();
            string Value(int i) => locations[i] < 0 ? "" : Directive(lines[locations[i]]).Value;
            void Set(int i, string value)
            {
                if (loading)
                {
                    return;
                }

                Remember(i + 1);
                int pos = locations[i];
                if (pos < 0)
                {
                    pos = lines.Count;
                    locations[i] = pos;
                    lines.Add("");
                }

                string tag = Directive(lines[pos]).Tag;
                lines[pos] = "{" + (tag.Length > 0 ? tag : slots[i]) + ": " + value + "}";
            }

            var title = Field(Value(0), UiStrings.SongTitle, s => Set(0, s));
            title.FontWeight = FontWeight.Bold;
            title.Margin = new(0, 0, 8, 0);
            // Respect alternate credits in ChordPro files without rewriting the supplied chart.
            string authorName = Value(3);
            if (authorName.Length == 0)
            {
                int fallback = lines.FindLastIndex(s => Directive(s).Tag is "composer" or "lyricist");
                if (fallback < 0)
                {
                    fallback = lines.FindLastIndex(s => Directive(s).Tag is "artist" or "subtitle" or "st");
                }

                if (fallback >= 0)
                {
                    authorName = Directive(lines[fallback]).Value;
                }
            }

            var author = Field(authorName, UiStrings.Author, s => Set(3, s));
            author.Margin = new(14, 0, 0, 0);
            var copyright = Field(Value(1), UiStrings.Copyright, s => Set(1, s));
            copyright.Margin = new(8, 0, 0, 0);
            HoverHint.SetTip(author, UiStrings.Author);
            HoverHint.SetTip(copyright, UiStrings.Copyright);
            var key = Field(Value(2), UiStrings.Key, s => Set(2, s));
            HoverHint.SetTip(key, UiStrings.WrittenKeyHint);
            var chooseKey = Icon("caret-down", UiStrings.ChooseSongKey, null);
            var keys = new ContextMenu();
            var minors = new MenuItem { Header = UiStrings.MinorKeys };
            keys.Items.Add(minors);
            foreach (string root in "C Db D Eb E F F# Gb G Ab A Bb B".Split())
            {
                var item = new MenuItem { Header = root };
                item.Click += (_, _) => key.Text = root;
                keys.Items.Add(item);
            }

            foreach (string minor in "Cm C#m Dm D#m Ebm Em Fm F#m Gm G#m Am Bbm Bm".Split())
            {
                var item = new MenuItem { Header = minor };
                item.Click += (_, _) => key.Text = minor;
                minors.Items.Add(item);
            }

            chooseKey.ContextMenu = keys;
            chooseKey.Click += (_, _) => keys.Open(chooseKey);
            metadata.Child = Layout("Auto", "2*,72,Auto,*,*", (title, 0, 0), (key, 0, 1), (chooseKey, 0, 2), (author, 0, 3), (copyright, 0, 4));
        }

        private void Render(int focusLine = -1)
        {
            loading = true;
            Select(null);
            HistoryButtons();
            metadata.IsVisible = section.IsVisible = bar.IsVisible = !raw;
            var modeLabel = raw ? UiStrings.VisualEditor : "ChordPro";
            mode.Content = Caption(raw ? "music-notes" : "code", modeLabel);
            AutomationProperties.SetName(mode, modeLabel);
            body.Children.Clear();
            if (raw)
            {
                source.Text = ContentText;
                body.Children.Add(source);
                loading = false;
                return;
            }

            Details();
            var blocks = Blocks();
            var grid = new SongColumns { Margin = new(0, 4, 12, 4) };
            grid.SetViewport(page.Bounds.Height - 8);
            LyricRow? target = null;
            foreach (var block in blocks)
            {
                grid.Children.Add(Heading(block));
                foreach (int index in block.Rows)
                {
                    var lyric = new LyricRow(lines[index], (text, typing) =>
                    {
                        if (loading || lines[index] == text)
                        {
                            return;
                        }

                        Remember(typing ? index + 5 : -1);
                        lines[index] = text;
                    }, Select, (before, after) =>
                    {
                        Remember();
                        lines[index] = before;
                        lines.Insert(index + 1, after);
                        Render(index + 1);
                    }, () =>
                    {
                        Remember();
                        lines.RemoveAt(index);
                        Render(index - 1);
                    });
                    if (index == focusLine)
                    {
                        target = lyric;
                    }

                    grid.Children.Add(lyric);
                }
            }

            page.Content = grid;
            body.Children.Add(page);
            loading = false;
            if (target != null)
            {
                Dispatcher.UIThread.Post(target.FocusText, DispatcherPriority.Loaded);
            }
        }

        private Control Heading(Block block)
        {
            var title = Field(block.Header < 0 ? UiStrings.Song : block.Label, UiStrings.SectionName, name =>
            {
                if (block.Header < 0)
                {
                    return;
                }

                Remember(block.Header + 5);
                lines[block.Header] = "{" + block.Tag + ": " + name + "}";
            });
            title.FontWeight = FontWeight.SemiBold;
            title.Background = Brush.Parse("#F1F4F7");
            title.IsReadOnly = block.Header < 0;
            var type = Icon("caret-down", UiStrings.ChangeSection, null);
            Menu(type, kind =>
            {
                Remember();
                var tag = Start(kind);
                if (block.Header == -1)
                {
                    lines.Insert(block.End, "{" + tag.Replace("start_", "end_") + "}");
                    lines.Insert(block.Rows.FirstOrDefault(block.End), "{" + tag + ": " + kind + "}");
                }
                else
                {
                    bool paired = block.End < lines.Count &&
                        (Directive(lines[block.End]).Tag is "eov" or "eoc" or "eob" ||
                         Directive(lines[block.End]).Tag.StartsWith("end_of_"));
                    if (paired)
                    {
                        lines[block.End] = "{" + tag.Replace("start_", "end_") + "}";
                    }

                    lines[block.Header] = "{" + (paired ? tag : "comment") + ": " + kind + "}";
                }

                Render();
            });
            var add = Btn(UiStrings.Line, () =>
            {
                Remember();
                int at = block.End;
                if (block.Header < 0)
                {
                    lines.Insert(block.Rows.FirstOrDefault(at), "{comment: " + block.Label + "}");
                    at++;
                }

                lines.Insert(at, "");
                Render(at);
            }, UiStrings.AddLyricLine, light: true, icon: "plus");
            add.Margin = new(8, 0, 0, 0);
            return Layout("Auto", "*,Auto,Auto", (title, 0, 0), (type, 0, 1), (add, 0, 2));
        }
    }
}
