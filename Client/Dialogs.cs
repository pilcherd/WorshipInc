using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Worship;

public sealed partial class Stage
{
    private void CloseDialog()
    {
        dialogCleanup?.Invoke();
        dialogCleanup = null;
        modal.IsVisible = false;
        surface.IsEnabled = true;
        modal.Child = null;
        error = null;
        Focus();
    }

    private void Dialog(string title, Control body, Action? cleanup = null, Action? back = null, Control? footer = null,
        double maxWidth = 700, bool scroll = true, string? headerNote = null)
    {
        CloseDialog();
        dialogCleanup = cleanup;
        error = Text("", 14, "#A0000B");
        error.TextWrapping = TextWrapping.Wrap;
        Control heading = Text(title, 23, bold: true);
        if (back != null)
        {
            heading = Row(Icon("arrow-left", UiStrings.BackToSettings, back), heading);
        }

        var close = Icon("x", UiStrings.Close, CloseDialog);
        var head = Layout("*", "*,Auto", (heading, 0, 0),
            (headerNote == null ? close : Row(Text(headerNote, 13, "#536C84"), close), 0, 1));
        head.Margin = new(0, 0, 0, 14);
        var content = Layout("Auto,*,Auto,Auto", "*", (head, 0, 0), (scroll ? Scroll(body) : body, 1, 0), (error, 2, 0));
        if (footer != null)
        {
            Grid.SetRow(footer, 3);
            content.Children.Add(footer);
        }

        modal.Child = new Border
        {
            Background = Brushes.White,
            Padding = new(22),
            CornerRadius = new(14),
            MaxWidth = maxWidth,
            MaxHeight = 760,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new(24),
            Child = content
        };
        modal.IsVisible = true;
        surface.IsEnabled = false;
    }

    private void Message(string message)
    {
        var body = Text(message, 16);
        body.TextWrapping = TextWrapping.Wrap;
        Dialog("Worship Inc", body);
    }

    private void Fail(Exception ex)
    {
        if (disposed)
        {
            return;
        }

        if (error != null)
        {
            error.Text = ex.Message;
        }
        else
        {
            Message(ex.Message);
        }
    }

    private Button TaskButton(string label, Func<Task> operation, string? icon = null)
    {
        var button = Btn(label, null, icon: icon);
        var caption = button.Content;
        button.Click += async (_, _) =>
        {
            var target = error;
            if (target != null)
            {
                target.Text = "";
            }

            button.IsEnabled = false;
            button.Content = UiStrings.Working;
            try
            {
                await operation();
            }
            catch (Exception ex)
            {
                if (target == error)
                {
                    Fail(ex);
                }
            }
            finally { button.IsEnabled = true; button.Content = caption; }
        };
        return button;
    }

    private void ConfirmClear()
    {
        var clear = Btn(UiStrings.ClearPlaylist, () => { CloseDialog(); ModifyPlaylist(PlaylistAction.Clear); }, icon: "trash");
        clear.Classes.Add("danger");
        Dialog(UiStrings.ClearThePlaylistPrompt, new StackPanel
        {
            Spacing = 16,
            Children =
            {
                Explanation(Online ? UiStrings.ClearGroupPlaylistNotice :
                    UiStrings.AllSongsWillStayInYourLibrary),
                Row(Btn(UiStrings.Cancel,CloseDialog,light:true),clear)
            }
        });
    }

    private void LibraryDialog() => LibraryDialog(false, false);

    private void LibraryDialog(bool sharedOnly, bool personalOnly = false, bool archived = false)
    {
        var filter = new TextBox { Watermark = UiStrings.SearchTitlesLyricsOrAuthors };
        Avalonia.Automation.AutomationProperties.SetName(filter, UiStrings.SearchSongs);
        var scroller = new ListBox { Background = Brushes.Transparent, BorderThickness = new(0), Padding = new(0) };
        scroller.Classes.Add("songs");
        Avalonia.Automation.AutomationProperties.SetName(scroller, UiStrings.SongResults);
        var empty = Text(UiStrings.NoMatchingSongs);
        empty.VerticalAlignment = VerticalAlignment.Top;
        var count = Text("", 14, "#5E6F85");
        int added = 0;
        var feedback = Text(UiStrings.DoubleClickSongHint, 13, "#08786E");
        feedback.IsVisible = !archived && !personalOnly && !sharedOnly;
        var privateOnly = new CheckBox { Content = UiStrings.PrivateOnly, IsVisible = !sharedOnly && !personalOnly };
        IEnumerable<Song> VisibleSongs() => library.Songs.Values.Where(s =>
        {
            var link = cloud?.Find(s.Id);
            return (privateOnly.IsChecked != true || s.IsPrivate) && (!personalOnly || (link == null && !s.IsPrivate))
                && (!sharedOnly || link != null) && (link?.Archived ?? false) == archived;
        });
        var shareMatches = Btn(UiStrings.ShareMatchingSongs, null);
        Guid[] filtered = [];
        shareMatches.Click += (_, _) => ShareSongs(filtered);
        void Add(Song song)
        {
            if (!feedback.IsVisible)
            {
                CloseDialog();
                ModifyPlaylist(PlaylistAction.Add, song);
                return;
            }

            var query = filter.Text;
            ModifyPlaylist(PlaylistAction.Add, song, () =>
            {
                if (!filter.IsEffectivelyVisible)
                {
                    return;
                }

                feedback.Text = $"{UiStrings.Added} {++added}   •   {song.Chart.Title}";
                // A delayed network reply must not erase the next search.
                if (filter.Text == query)
                {
                    filter.Text = "";
                }

                filter.Focus();
            });
        }

        void List(bool reset = false)
        {
            var matches = SongSearch.Find(VisibleSongs(), filter.Text);
            count.Text = SongCount(matches.Count);
            filtered = matches.Select(s => s.Song.Id).ToArray();
            shareMatches.IsEnabled = filtered.Length > 0;
            empty.IsVisible = matches.Count == 0;
            scroller.ItemsSource = matches;
            if (reset && scroller.FindDescendantOfType<ScrollViewer>() is { } scroll)
            {
                scroll.Offset = default;
            }
        }

        // ListBox virtualizes the entire search result, including lyric excerpts.
        scroller.ItemTemplate = new FuncDataTemplate<SongMatch>((match, _) =>
            {
                // Avalonia clears a recycled row's content when the query changes.
                if (match == null)
                {
                    return null;
                }

                var (song, excerpt) = match;
                var chart = song.Chart;
                var title = Text(chart.Title, 16, bold: true);
                var link = cloud?.Find(song.Id);
                string status = song.IsPrivate ? UiStrings.Private : link switch
                {
                    null => localSync == null ? "" : UiStrings.LocalGroup, { NeedsReview: true } => UiStrings.Conflict, { Pending: true } => UiStrings.Pending,
                    { Archived: true } => UiStrings.Archived,
                    _ => UiStrings.Shared
                };
                var desc = Text(string.Join("   •   ", new[] { status, chart.Key, chart.Author }.Where(s => s.Length > 0)), 13, "#5E6F85");
                var details = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Spacing = 2,
                    Margin = new(0, 7, 8, 7),
                    Children = { title }
                };
                if (excerpt != null)
                {
                    details.Children.Add(Text("“" + excerpt + "”", 13, "#08786E"));
                }

                if (desc.Text?.Length > 0)
                {
                    details.Children.Add(desc);
                }

                details.Children.Add(Text(PlaySummary(song.Id), 12, "#536C84"));
                var actions = Actions();
                actions.MaxWidth = Math.Max(220, Math.Min(500, width * .52));
                if (link != null)
                {
                    actions.Children.Add(Btn(UiStrings.HistoryOptions, () => SongOptions(song), light: true, icon: "clock-counter-clockwise"));
                }
                else
                {
                    actions.Children.Add(Btn(UiStrings.PrivateCopy, () => CopyDialog(song), UiStrings.MakePrivateCopy, light: true));
                    if (!song.IsPrivate && cloud?.CanWrite == true && localSync == null)
                    {
                        actions.Children.Add(Btn(UiStrings.Share, () => ShareSongs([song.Id]), light: true));
                    }
                }

                if (!archived && (link == null || cloud?.CanWrite == true))
                {
                    actions.Children.Add(Btn(UiStrings.Edit, () => Editor(song), light: true, icon: "pencil-simple"));
                }

                var row = new Border
                {
                    Background = Brushes.Transparent,
                    BorderBrush = Brush.Parse("#E3EAF0"),
                    BorderThickness = new(0, 0, 0, 1),
                    Child = Layout("Auto", "*,Auto", (details, 0, 0), (actions, 0, 1))
                };
                if (!archived && !(Online && song.IsPrivate))
                {
                    actions.Children.Add(Btn(UiStrings.Add, () => Add(song), icon: "plus"));
                    if (feedback.IsVisible)
                    {
                        row.DoubleTapped += (_, e) =>
                    {
                        if (e.Source is Visual source && source.GetSelfAndVisualAncestors().Contains(actions))
                        {
                            return;
                        }

                        e.Handled = true;
                        Add(song);
                    };
                    }
                }

                return row;
            });
        List();
        filter.TextChanged += (_, _) => List(true);
        privateOnly.IsCheckedChanged += (_, _) => List(true);
        var tools = personalOnly ? Actions(shareMatches, Btn(UiStrings.Back, CloudDialog, light: true)) :
            sharedOnly ? Actions(Btn(UiStrings.Back, CloudDialog, light: true)) :
            Actions(Btn(UiStrings.NewSong, () => Editor(null), icon: "file-plus"), TaskButton(UiStrings.PasteSong, PasteSong, "clipboard-plus"),
                TaskButton(UiStrings.OpenFile, ImportFile, "folder-open"),
                Btn(UiStrings.SharedLibrary, CloudDialog, light: true, icon: "cloud"));
        foreach (var b in tools.Children.OfType<Button>())
        {
            b.Padding = new(8, 6);
        }

        var localInfo = Explanation("");
        localInfo.IsVisible = localSync != null && !sharedOnly && !personalOnly;
        void Refresh()
        {
            localInfo.Text = localStatus;
            List();
        }

        var header = new StackPanel
        {
            Spacing = 12,
            Margin = new(0, 0, 0, 8),
            Children =
            {
                tools,localInfo,
                filter, Layout("Auto","*,Auto,14,Auto",(feedback,0,0),(count,0,1),(privateOnly,0,3))
            }
        };
        Dialog(archived ? UiStrings.ArchivedSongs : personalOnly ? UiStrings.SharePersonalSongs : sharedOnly ? UiStrings.SharedSongs : UiStrings.SongLibrary,
            Layout("Auto,*", "*", (header, 0, 0), (scroller, 1, 0), (empty, 1, 0)), () => refreshBrowser = null, maxWidth: 840, scroll: false);
        refreshBrowser = Refresh;
        if (localInfo.IsVisible)
        {
            Refresh();
        }

        filter.Focus();
    }

    private void CopyDialog(Song original)
    {
        var name = new TextBox { Text = library.PrivateTitle(original), Watermark = UiStrings.PrivateSongTitle };
        Dialog(UiStrings.CreatePrivateCopy, new StackPanel
        {
            Spacing = 12,
            Children =
        {
            Explanation(UiStrings.PrivateSongCopyHint),
            name, Row(Btn(UiStrings.Cancel,LibraryDialog,light:true),Btn(UiStrings.CreatePrivateCopy,()=>
            {
                try { Editor(library.PrivateCopy(original,name.Text ?? "")); }
                catch (Exception ex) { Fail(ex); }
            }))
        }
        });
        name.Focus();
        name.SelectAll();
    }

    private async Task ImportFile()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top == null)
        {
            return;
        }

        var files = await top.StorageProvider.OpenFilePickerAsync(new()
        {
            Title = UiStrings.ImportChordProOrWorshipIncXML,
            AllowMultiple = true
        });
        foreach (var selected in files)
        {
            using var file = selected;
            using var input = await file.OpenReadAsync();
            using var reader = new StreamReader(input);
            string text = await reader.ReadToEndAsync();
            var song = text.TrimStart().StartsWith('<') ? LegacySong.FromXml(text) : Song.FromFile(Guid.NewGuid(), text);
            SaveChart(song);
        }

        if (files.Count > 0)
        {
            LibraryDialog();
        }
    }

    private void SaveChart(Song song, bool fromEditor = false)
    {
        // File imports are personal even when the source reuses a shared ID.
        if (!fromEditor && (cloud?.Find(song.Id) != null || library.Songs.GetValueOrDefault(song.Id)?.IsPrivate == true))
        {
            song = new Song(Guid.NewGuid(), song.Source) { IsPrivate = song.IsPrivate };
        }

        if (cloud?.Find(song.Id) != null)
        {
            cloud.Edit(song);
            nextSync = DateTime.UtcNow;
        }
        else
        {
            library.Store(song);
        }

        if (localSync != null && !song.IsPrivate && LocalEligible(song.Id))
        {
            Poll();
            if (Online)
            {
                return;
            }
        }

        if (CanEdit && (!Online || !song.IsPrivate) && list.Items.Any(e => e.Song.Id == song.Id))
        {
            Change(list.Replace(song));
        }
    }

    private void Settings()
    {
        // Leave room for the overlay scrollbar even when its thumb expands on hover.
        var panel = new StackPanel { Spacing = 5, Margin = new(0, 0, 16, 0) };
        void Section(string name)
        {
            var label = Text(name, 12, "#536C84", true);
            label.LetterSpacing = 1.4;
            label.Margin = new(3, 10, 0, 3);
            panel.Children.Add(label);
        }

        void Link(string icon, string title, string summary, Action action)
        {
            var button = Btn(title, action, light: true);
            button.HorizontalAlignment = button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Padding = new(12, 9);
            var badge = new Border
            {
                Width = 36,
                Height = 36,
                CornerRadius = new(9),
                Background = Brush.Parse("#DDF4EE"),
                Child = Glyph(icon, 21, "#08786E")
            };
            var description = Text(summary, 13, "#47627A");
            description.TextWrapping = TextWrapping.Wrap;
            var label = new StackPanel { Spacing = 2, Children = { Text(title, 16, bold: true), description } };
            button.Content = Layout("Auto", "36,12,*,24", (badge, 0, 0), (label, 0, 2), (Glyph("caret-right", 18, "#47627A"), 0, 3));
            panel.Children.Add(button);
        }

        var language = UiStrings.Language;
        panel.Children.Add(Pair(Text(language, 16, bold: true),
            Choice(language, Ui.Names, Array.IndexOf(Ui.Codes, Ui.Preference), index =>
            {
                if (Ui.Codes[index] == Ui.Preference)
                {
                    return;
                }

                try
                {
                    Ui.Save(profile, Ui.Codes[index]);
                    Draw();
                    Settings();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Fail(ex); }
            })));
        Section(UiStrings.DisplayHeading);
        if (!SingleView || TabletDisplay != null)
        {
            Link("projector-screen", UiStrings.ExternalDisplay, UiStrings.ExternalDisplaySummary, ExternalDisplay);
        }
        else
        {
            panel.Children.Add(Explanation(UiStrings.ProjectorSetup));
        }

        Link("music-notes", UiStrings.SongSheet, UiStrings.SongDisplaySummary, SheetSettings);
        if (WindowsAwake != null || TabletAwake != null)
        {
            var title = UiStrings.KeepScreenAwake;
            var toggle = new ToggleSwitch { IsChecked = library.KeepScreenAwake, OnContent = null, OffContent = null };
            Avalonia.Automation.AutomationProperties.SetName(toggle, title);
            toggle.IsCheckedChanged += (_, _) =>
            {
                bool enabled = toggle.IsChecked == true;
                if (enabled == library.KeepScreenAwake)
                {
                    return;
                }

                WindowsAwake?.SetEnabled(enabled);
                TabletAwake?.SetEnabled(enabled);
                library.KeepScreenAwake = enabled;
                Persist();
            };
            var label = new StackPanel
            {
                Spacing = 2,
                Children ={
                Text(title,16,bold:true),Text(UiStrings.KeepAwakeHint,13,"#47627A")
            }
            };
            var badge = new Border
            {
                Width = 36,
                Height = 36,
                CornerRadius = new(9),
                Background = Brush.Parse("#DDF4EE"),
                Child = Glyph("clock", 21, "#08786E")
            };
            panel.Children.Add(new Border
            {
                Background = Brush.Parse("#F5F8FB"),
                BorderBrush = Brush.Parse("#DEE6EE"),
                BorderThickness = new(1),
                CornerRadius = new(9),
                Padding = new(12, 9),
                Child = Layout("Auto", "36,12,*,Auto", (badge, 0, 0), (label, 0, 2), (toggle, 0, 3))
            });
        }

        Section(UiStrings.SharingHeading);
        Link("users-three", UiStrings.PlayTogether, Connected ? GroupStatus : UiStrings.PublishOrJoinALocalGroup,
            () => ShowGroup(Settings));
        Link("broadcast", UiStrings.Publishing, PublishLabel(PublishingMode), PublishingSettings);
        Link("check", UiStrings.RememberedDevices, UiStrings.AutomaticApprovalsAndLocalLibraryChoices, RememberedDevices);
        if (OperatingSystem.IsWindows() && !SingleView)
        {
            Link("broadcast", UiStrings.Firewall, UiStrings.CheckAccessForLocalPublishing, async () => await CheckFirewall());
        }

        var access = credentialProblem ? UiStrings.ReconnectRequired : keys switch
        {
            { Editor: not null, Reader: not null } => UiStrings.EditorAndMusician,
            { Editor: not null } => UiStrings.Editor,
            { Reader: not null } => UiStrings.Musician,
            _ => UiStrings.NotConnected
        };
        Link("key", UiStrings.AzureSASSettings, UiStrings.SharedLibrary + "   /   " + access, ConnectDialog);
        if (cloud != null)
        {
            Link("cloud", UiStrings.ManageLibrary, cloud switch
            {
                { Conflicts: > 0 } => UiStrings.ReviewChanges + "  •  " + cloud.Conflicts,
                { Running: true } => UiStrings.Syncing,
                { Pending: > 0 } => UiStrings.Pending + " • " + cloud.Pending,
                _ => UiStrings.SyncShareAndReviewSongs
            }, CloudDialog);
        }

        Dialog(UiStrings.Settings, panel, maxWidth: 606, headerNote: "v" + App.BuildVersion);
    }

    private void SheetSettings()
    {
        var panel = new StackPanel { Spacing = 12 };
        var size = Text($"{font:0} pt");
        void Zoom(int delta)
        {
            font = Math.Clamp(font + delta, Library.MinTextSize, Library.MaxTextSize);
            library.TextSize = (int)font;
            size.Text = $"{font:0} pt";
            Persist();
            Draw();
        }

        panel.Children.Add(Layout("Auto", "*,Auto", (Text(UiStrings.MaximumSongTextSize, 16, bold: true), 0, 0),
            (Row(Icon("minus", UiStrings.SmallerText, () => Zoom(-1)), size, Icon("plus", UiStrings.LargerText, () => Zoom(1))), 0, 1)));
        var show = new CheckBox { Content = UiStrings.ShowChordsOnMySongSheet, IsChecked = chords };
        show.IsCheckedChanged += (_, _) => { chords = show.IsChecked == true; Persist(); Draw(); };
        panel.Children.Add(show);
        var sequence = new CheckBox { Content = UiStrings.ShowSequencePanelForAllSongs, IsChecked = library.ShowSequence };
        Avalonia.Automation.AutomationProperties.SetName(sequence, UiStrings.ShowSequencePanel);
        sequence.IsCheckedChanged += (_, _) =>
        {
            library.ShowSequence = sequence.IsChecked == true;
            Persist();
            Draw();
        };
        panel.Children.Add(sequence);
        void BackgroundRow(Guid? id, string name)
        {
            var choose = TaskButton(UiStrings.ChooseImage, async () =>
            {
                if (TopLevel.GetTopLevel(this) is not { } top)
                {
                    return;
                }

                await backgrounds.Choose(top.StorageProvider, id);
                Draw();
                SheetSettings();
            }, "image-square");
            var reset = Btn(id == null ? UiStrings.RestoreSea : UiStrings.UseGeneral, () =>
            {
                try
                {
                    backgrounds.Reset(id);
                    Draw();
                    SheetSettings();
                }
                catch (Exception ex) { Fail(ex); }
            }, light: true, enabled: backgrounds.Has(id));
            panel.Children.Add(Text(name, 16, bold: true));
            panel.Children.Add(Row(choose, reset));
        }

        BackgroundRow(null, UiStrings.GeneralBackground);
        if (list.Current is { } entry)
        {
            BackgroundRow(entry.Song.Id, UiStrings.SongBackground + "   /   " + entry.Song.Chart.Title);
        }

        Dialog(UiStrings.SongSheet, panel, back: Settings, maxWidth: 570);
    }
}
