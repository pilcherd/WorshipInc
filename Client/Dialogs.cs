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
        double maxWidth=700, bool scroll=true)
    {
        CloseDialog();
        dialogCleanup = cleanup;
        error = Text("", 14, "#A0000B");
        error.TextWrapping = TextWrapping.Wrap;
        Control heading = Text(title,23,bold:true);
        if (back!=null) heading=Row(Icon("arrow-left",Ui.T("Back to settings"),back),heading);
        var head = Layout("*","*,Auto",(heading,0,0),(Icon("x",Ui.T("Close"), CloseDialog),0,1));
        head.Margin = new(0,0,0,14);
        var content = Layout("Auto,*,Auto,Auto","*",(head,0,0),(scroll ? Scroll(body) : body,1,0),(error,2,0));
        if (footer!=null) { Grid.SetRow(footer,3); content.Children.Add(footer); }
        modal.Child = new Border
        {
            Background = Brushes.White, Padding = new(22), CornerRadius = new(14),
            MaxWidth = maxWidth, MaxHeight = 760, VerticalAlignment = VerticalAlignment.Center,
            Margin = new(24), Child = content
        };
        modal.IsVisible = true;
        surface.IsEnabled = false;
    }

    private void Message(string message)
    {
        var body = Text(message,16);
        body.TextWrapping = TextWrapping.Wrap;
        Dialog("Worship Inc", body);
    }
    private void Fail(Exception ex)
    {
        if (disposed) return;
        if (error != null) error.Text = ex.Message;
        else Message(ex.Message);
    }

    private Button TaskButton(string label, Func<Task> operation, string? icon = null)
    {
        var button = Btn(label,null,icon:icon);
        var caption = button.Content;
        button.Click += async (_,_) =>
        {
            var target = error;
            if (target != null) target.Text = "";
            button.IsEnabled = false;
            button.Content = Ui.T("Working…");
            try { await operation(); }
            catch (Exception ex) { if (target == error) Fail(ex); }
            finally { button.IsEnabled = true; button.Content = caption; }
        };
        return button;
    }

    private void ConfirmClear()
    {
        var clear = Btn(Ui.T("Clear playlist"),()=>{ CloseDialog(); ModifyPlaylist(PlaylistAction.Clear); },icon:"trash");
        clear.Classes.Add("danger");
        Dialog(Ui.T("Clear the playlist?"), new StackPanel
        {
            Spacing = 16, Children =
            {
                Explanation(Online ? Ui.T("This clears the playlist for everyone. The leader’s live song stays on screen until they select another song.") :
                    Ui.T("All songs will stay in your library.")),
                Row(Btn(Ui.T("Cancel"),CloseDialog,light:true),clear)
            }
        });
    }

    private void LibraryDialog() => LibraryDialog(false,false);
    private void LibraryDialog(bool sharedOnly,bool personalOnly=false,bool archived=false)
    {
        var filter = new TextBox { Watermark = Ui.T("Search titles, lyrics or authors") };
        Avalonia.Automation.AutomationProperties.SetName(filter,Ui.T("Search songs"));
        var scroller=new ListBox { Background=Brushes.Transparent, BorderThickness=new(0), Padding=new(0) };
        scroller.Classes.Add("songs");
        Avalonia.Automation.AutomationProperties.SetName(scroller,Ui.T("Song results"));
        var empty=Text(Ui.T("No matching songs."));
        empty.VerticalAlignment=VerticalAlignment.Top;
        var count = Text("",14,"#5E6F85");
        int added=0;
        var feedback=Text(Ui.T("Double-click a song to add it and keep browsing."),13,"#08786E");
        feedback.IsVisible=!archived && !personalOnly && !sharedOnly;
        var privateOnly = new CheckBox { Content=Ui.T("Private only"), IsVisible=!sharedOnly && !personalOnly };
        IEnumerable<Song> VisibleSongs() => library.Songs.Values.Where(s=>
        {
            var link = cloud?.Find(s.Id);
            return (privateOnly.IsChecked!=true || s.IsPrivate) && (!personalOnly || (link==null && !s.IsPrivate))
                && (!sharedOnly || link!=null) && (link?.Archived??false)==archived;
        });
        var shareMatches = Btn(Ui.T("Share matching songs"),null);
        Guid[] filtered = [];
        shareMatches.Click += (_,_)=>ShareSongs(filtered);
        void Add(Song song)
        {
            if (!feedback.IsVisible)
            {
                CloseDialog();
                ModifyPlaylist(PlaylistAction.Add,song);
                return;
            }
            var query=filter.Text;
            ModifyPlaylist(PlaylistAction.Add,song,()=>
            {
                if (!filter.IsEffectivelyVisible) return;
                feedback.Text=$"{Ui.T("Added")} {++added}   •   {song.Chart.Title}";
                // A delayed network reply must not erase the next search.
                if (filter.Text==query) filter.Text="";
                filter.Focus();
            });
        }
        void List(bool reset=false)
        {
            var matches=SongSearch.Find(VisibleSongs(),filter.Text);
            count.Text=SongCount(matches.Count);
            filtered = matches.Select(s=>s.Song.Id).ToArray();
            shareMatches.IsEnabled = filtered.Length>0;
            empty.IsVisible=matches.Count==0;
            scroller.ItemsSource=matches;
            if (reset && scroller.FindDescendantOfType<ScrollViewer>() is {} scroll) scroll.Offset=default;
        }
        // ListBox virtualizes the entire search result, including lyric excerpts.
        scroller.ItemTemplate=new FuncDataTemplate<SongMatch>((match,_)=>
            {
                // Avalonia clears a recycled row's content when the query changes.
                if (match==null) return null;
                var (song,excerpt)=match;
                var chart = song.Chart;
                var title = Text(chart.Title,16,bold:true);
                var link = cloud?.Find(song.Id);
                string status = song.IsPrivate ? Ui.T("Private") : link switch
                {
                    null=>localSync==null ? "" : Ui.T("Local group"), { NeedsReview:true }=>Ui.T("Conflict"), { Pending:true }=>Ui.T("Pending"),
                    { Archived:true }=>Ui.T("Archived"), _=>Ui.T("Shared")
                };
                var desc = Text(string.Join("   •   ",new[]{status,chart.Key,chart.Author}.Where(s=>s.Length>0)),13,"#5E6F85");
                var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing=2,
                    Margin=new(0,7,8,7),Children = { title } };
                if (excerpt!=null) details.Children.Add(Text("“"+excerpt+"”",13,"#08786E"));
                if (desc.Text?.Length>0) details.Children.Add(desc);
                details.Children.Add(Text(PlaySummary(song.Id),12,"#536C84"));
                var actions = Actions();
                actions.MaxWidth=Math.Max(220,Math.Min(500,width*.52));
                if (link != null) actions.Children.Add(Btn(Ui.T("History & options"),()=>SongOptions(song),light:true,icon:"clock-counter-clockwise"));
                else
                {
                    actions.Children.Add(Btn(Ui.T("Private copy"),()=>CopyDialog(song),Ui.T("Make private copy"),light:true));
                    if (!song.IsPrivate && cloud?.CanWrite==true && localSync==null)
                        actions.Children.Add(Btn(Ui.T("Share"),()=>ShareSongs([song.Id]),light:true));
                }
                if (!archived && (link==null || cloud?.CanWrite==true))
                    actions.Children.Add(Btn(Ui.T("Edit"),()=>Editor(song),light:true,icon:"pencil-simple"));
                var row=new Border { Background=Brushes.Transparent,BorderBrush=Brush.Parse("#E3EAF0"),BorderThickness=new(0,0,0,1),
                    Child=Layout("Auto","*,Auto",(details,0,0),(actions,0,1)) };
                if (!archived && !(Online && song.IsPrivate))
                {
                    actions.Children.Add(Btn(Ui.T("Add"),()=>Add(song),icon:"plus"));
                    if (feedback.IsVisible) row.DoubleTapped+=(_,e)=>
                    {
                        if (e.Source is Visual source && source.GetSelfAndVisualAncestors().Contains(actions)) return;
                        e.Handled=true;
                        Add(song);
                    };
                }
                return row;
            });
        List();
        filter.TextChanged += (_,_)=>List(true);
        privateOnly.IsCheckedChanged += (_,_)=>List(true);
        var tools = personalOnly ? Actions(shareMatches,Btn(Ui.T("Back"),CloudDialog,light:true)) :
            sharedOnly ? Actions(Btn(Ui.T("Back"),CloudDialog,light:true)) :
            Actions(Btn(Ui.T("New song"),()=>Editor(null),icon:"file-plus"),TaskButton(Ui.T("Paste song"),PasteSong,"clipboard-plus"),
                TaskButton(Ui.T("Open file"),ImportFile,"folder-open"),Btn("Central",CentralDialog,Ui.T("Import from Central"),light:true,icon:"cloud-arrow-down"),
                Btn(Ui.T("Shared library"),CloudDialog,light:true,icon:"cloud"));
        foreach (var b in tools.Children.OfType<Button>()) b.Padding=new(8,6);
        var localInfo = Explanation("");
        localInfo.IsVisible=localSync!=null && !sharedOnly && !personalOnly;
        void Refresh()
        {
            localInfo.Text=localStatus;
            List();
        }
        var header=new StackPanel
        {
            Spacing = 12, Margin=new(0,0,0,8), Children =
            {
                tools,localInfo,
                filter, Layout("Auto","*,Auto,14,Auto",(feedback,0,0),(count,0,1),(privateOnly,0,3))
            }
        };
        Dialog(archived?Ui.T("Archived songs"):personalOnly?Ui.T("Share personal songs"):sharedOnly?Ui.T("Shared songs"):Ui.T("Song library"),
            Layout("Auto,*","*",(header,0,0),(scroller,1,0),(empty,1,0)),()=>refreshBrowser=null,maxWidth:840,scroll:false);
        refreshBrowser=Refresh;
        if (localInfo.IsVisible) Refresh();
        filter.Focus();
    }

    private void CopyDialog(Song original)
    {
        var name = new TextBox { Text=library.PrivateTitle(original), Watermark=Ui.T("Private song title") };
        Dialog(Ui.T("Create private copy"),new StackPanel { Spacing=12, Children=
        {
            Explanation(Ui.T("Give your copy a different title. It stays on this device, independent of the original, and is excluded from sync and shared playlists.")),
            name, Row(Btn(Ui.T("Cancel"),LibraryDialog,light:true),Btn(Ui.T("Create private copy"),()=>
            {
                try { Editor(library.PrivateCopy(original,name.Text ?? "")); }
                catch (Exception ex) { Fail(ex); }
            }))
        }});
        name.Focus();
        name.SelectAll();
    }

    private async Task ImportFile()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new()
        {
            Title = Ui.T("Import ChordPro or Worship Inc XML"), AllowMultiple = true
        });
        foreach (var selected in files)
        {
            using var file = selected;
            using var input = await file.OpenReadAsync();
            using var reader = new StreamReader(input);
            string text = await reader.ReadToEndAsync();
            var song = text.TrimStart().StartsWith('<') ? LegacySong.FromXml(text) : Song.FromFile(Guid.NewGuid(),text);
            SaveChart(song);
        }
        if (files.Count > 0) LibraryDialog();
    }

    private void SaveChart(Song song,bool fromEditor=false)
    {
        // File and Central imports are personal even when the source reuses a shared ID.
        if (!fromEditor && (cloud?.Find(song.Id)!=null || library.Songs.GetValueOrDefault(song.Id)?.IsPrivate==true))
            song = new Song(Guid.NewGuid(),song.Source) { IsPrivate=song.IsPrivate };
        if (cloud?.Find(song.Id)!=null)
        {
            cloud.Edit(song);
            nextSync = DateTime.UtcNow;
        }
        else library.Store(song);
        if (localSync!=null && !song.IsPrivate && LocalEligible(song.Id)) { Poll(); if (Online) return; }
        if (CanEdit && (!Online || !song.IsPrivate) && list.Items.Any(e=>e.Song.Id == song.Id))
            Change(list.Replace(song));
    }

    private void CentralDialog()
    {
        Central? api = null;
        var url = new TextBox { Text = "https://central.worshipinc.com/", Watermark = Ui.T("Central website address (https://…)") };
        var user = new TextBox { Watermark = Ui.T("Username") };
        var password = new TextBox { Watermark = Ui.T("Password"), PasswordChar = '●' };
        var panel = new StackPanel { Spacing = 12 };
        var group = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        var query = new TextBox { Watermark = Ui.T("Song title") };
        var results = new StackPanel { Spacing = 6 };
        bool closed = false;

        async Task Search()
        {
            if (api == null || group.SelectedItem is not Group selected) return;
            var hits = await api.Search(selected.GroupID, query.Text ?? "");
            if (closed) return;
            results.Children.Clear();
            if (hits.Length == 0) results.Children.Add(Text(Ui.T("No approved songs found.")));
            foreach (var hit in hits)
            {
                var row = Text(hit.SongName+"   "+hit.OriginalKey,16);
                var import = TaskButton(cloud?.Find(hit.SongID)!=null ? Ui.T("Import personal copy") :
                    library.Songs.ContainsKey(hit.SongID) ? Ui.T("Replace local copy") : Ui.T("Import"), async () =>
                {
                    var song = await api.Import(hit.SongID);
                    if (closed) return;
                    SaveChart(song);
                    LibraryDialog();
                });
                results.Children.Add(Layout("48","*,Auto",(row,0,0),(import,0,1)));
            }
        }
        async Task Login()
        {
            api?.Dispose();
            api = new Central(url.Text ?? "");
            var groups = await api.Login(user.Text ?? "",password.Text ?? "");
            password.Text = "";
            if (closed) return;
            if (groups.Length == 0) throw new InvalidDataException(Ui.T("This account has no groups."));
            group.ItemsSource = groups;
            group.SelectedIndex = 0;
            panel.Children.Clear();
            panel.Children.Add(group);
            panel.Children.Add(Layout("Auto","*,Auto",(query,0,0),(TaskButton(Ui.T("Search"), Search),0,1)));
            panel.Children.Add(results);
            await Search();
        }
        panel.Children.AddRange([url,user,password,TaskButton(Ui.T("Sign in"),Login)]);
        Dialog(Ui.T("Import from Central"),panel,()=>{ closed = true; api?.Dispose(); });
    }

    private void Settings()
    {
        var panel = new StackPanel { Spacing = 5 };
        void Section(string name)
        {
            var label=Text(name,12,"#536C84",true);
            label.LetterSpacing=1.4;
            label.Margin=new(3,10,0,3);
            panel.Children.Add(label);
        }
        void Link(string icon,string title,string summary,Action action)
        {
            var button=Btn(title,action,light:true);
            button.HorizontalAlignment=button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            button.Padding=new(12,9);
            var badge=new Border { Width=36,Height=36,CornerRadius=new(9),Background=Brush.Parse("#DDF4EE"),
                Child=Glyph(icon,21,"#08786E") };
            var description=Text(summary,13,"#47627A");
            description.TextWrapping=TextWrapping.Wrap;
            var label=new StackPanel { Spacing=2, Children={ Text(title,16,bold:true),description } };
            button.Content=Layout("Auto","36,12,*,24",(badge,0,0),(label,0,2),(Glyph("caret-right",18,"#47627A"),0,3));
            panel.Children.Add(button);
        }
        var language = Ui.T("Language");
        panel.Children.Add(Pair(Text(language,16,bold:true),
            Choice(language,Ui.Names,Array.IndexOf(Ui.Codes,Ui.Preference),index=>
            {
                if (Ui.Codes[index]==Ui.Preference) return;
                try
                {
                    Ui.Save(profile,Ui.Codes[index]);
                    Draw();
                    Settings();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Fail(ex); }
            })));
        Section(Ui.T("DISPLAY"));
        if (!SingleView || TabletDisplay!=null)
            Link("projector-screen",Ui.T("External display"),Ui.T("Font size, layout, colours, backgrounds, CCLI and control"),ExternalDisplay);
        else
            panel.Children.Add(Explanation("To control a projector, join or publish a group and tap the projector on the song sheet. Set up the display on the connected computer."));
        Link("music-notes",Ui.T("Song sheet"),Ui.T("Text size, chords, sequence panel and backgrounds"),SheetSettings);
        if (WindowsAwake!=null || TabletAwake!=null)
        {
            var title=Ui.T("Keep screen awake");
            var toggle=new ToggleSwitch { IsChecked=library.KeepScreenAwake,OnContent=null,OffContent=null };
            Avalonia.Automation.AutomationProperties.SetName(toggle,title);
            toggle.IsCheckedChanged+=(_,_)=>
            {
                bool enabled=toggle.IsChecked==true;
                if (enabled==library.KeepScreenAwake) return;
                WindowsAwake?.SetEnabled(enabled);
                TabletAwake?.SetEnabled(enabled);
                library.KeepScreenAwake=enabled;
                Persist();
            };
            var label=new StackPanel { Spacing=2,Children={
                Text(title,16,bold:true),Text(Ui.T("Prevent idle sleep while Worship Inc is active."),13,"#47627A")
            }};
            var badge=new Border { Width=36,Height=36,CornerRadius=new(9),Background=Brush.Parse("#DDF4EE"),
                Child=Glyph("clock",21,"#08786E") };
            panel.Children.Add(new Border
            {
                Background=Brush.Parse("#F5F8FB"),BorderBrush=Brush.Parse("#DEE6EE"),BorderThickness=new(1),
                CornerRadius=new(9),Padding=new(12,9),
                Child=Layout("Auto","36,12,*,Auto",(badge,0,0),(label,0,2),(toggle,0,3))
            });
        }
        Section(Ui.T("SHARING"));
        Link("users-three",Ui.T("Play together"),Connected ? GroupStatus : Ui.T("Publish or join a local group"),
            ()=>ShowGroup(Settings));
        Link("broadcast",Ui.T("Publishing"),PublishLabel(PublishingMode),PublishingSettings);
        Link("check",Ui.T("Remembered devices"),Ui.T("Automatic approvals and local library choices"),RememberedDevices);
        if (OperatingSystem.IsWindows() && !SingleView)
            Link("broadcast","Windows Firewall",Ui.T("Check access for local publishing"),async ()=>await CheckFirewall());
        var access = credentialProblem ? Ui.T("Reconnect required") : keys switch
        {
            { Editor: not null, Reader: not null } => Ui.T("Editor and musician"),
            { Editor: not null } => Ui.T("Editor"),
            { Reader: not null } => Ui.T("Musician"),
            _ => Ui.T("Not connected")
        };
        Link("key",Ui.T("Azure SAS settings"),Ui.T("Shared library")+"   /   "+access,ConnectDialog);
        if (cloud!=null) Link("cloud",Ui.T("Manage library"),cloud switch
        {
            { Conflicts: >0 } => Ui.T("Review changes")+"  •  "+cloud.Conflicts,
            { Running:true } => Ui.T("Syncing…"),
            { Pending: >0 } => Ui.T("Pending")+" • "+cloud.Pending,
            _ => Ui.T("Sync, share and review songs")
        },CloudDialog);
        if (list.Current is {} entry && (peer==null || songsOnly) && CanEdit)
        {
            Section(Ui.T("CURRENT SONG"));
            Link("pencil-simple",Ui.T("Edit song"),entry.Song.Chart.Title,()=>Editor(entry.Song));
        }
        Dialog(Ui.T("Settings"),panel,maxWidth:590);
    }

    private void SheetSettings()
    {
        var panel=new StackPanel { Spacing=12 };
        var size = Text($"{font:0} pt");
        void Zoom(int delta)
        {
            font=Math.Clamp(font+delta,12,32);
            library.TextSize=(int)font;
            size.Text=$"{font:0} pt";
            Persist(); Draw();
        }
        panel.Children.Add(Layout("Auto","*,Auto",(Text(Ui.T("Maximum song text size"),16,bold:true),0,0),
            (Row(Icon("minus",Ui.T("Smaller text"),()=>Zoom(-1)),size,Icon("plus",Ui.T("Larger text"),()=>Zoom(1))),0,1)));
        var show=new CheckBox { Content=Ui.T("Show chords on my song sheet"),IsChecked=chords };
        show.IsCheckedChanged+=(_,_)=>{ chords=show.IsChecked==true; Persist(); Draw(); };
        panel.Children.Add(show);
        var sequence=new CheckBox { Content=Ui.T("Show sequence panel for all songs"),IsChecked=library.ShowSequence };
        Avalonia.Automation.AutomationProperties.SetName(sequence,Ui.T("Show sequence panel"));
        sequence.IsCheckedChanged+=(_,_)=>
        {
            library.ShowSequence=sequence.IsChecked==true;
            Persist();
            Draw();
        };
        panel.Children.Add(sequence);
        void BackgroundRow(Guid? id, string name)
        {
            var choose = TaskButton(Ui.T("Choose image"),async ()=>
            {
                if (TopLevel.GetTopLevel(this) is not {} top) return;
                await backgrounds.Choose(top.StorageProvider,id);
                Draw(); SheetSettings();
            },"image-square");
            var reset = Btn(id == null ? Ui.T("Restore sea") : Ui.T("Use general"),()=>
            {
                try { backgrounds.Reset(id); Draw(); SheetSettings(); }
                catch (Exception ex) { Fail(ex); }
            },light:true,enabled:backgrounds.Has(id));
            panel.Children.Add(Text(name,16,bold:true));
            panel.Children.Add(Row(choose,reset));
        }
        BackgroundRow(null,Ui.T("General background"));
        if (list.Current is {} entry)
        {
            BackgroundRow(entry.Song.Id,Ui.T("Song background")+"   /   "+entry.Song.Chart.Title);
        }
        Dialog(Ui.T("Song sheet"),panel,back:Settings,maxWidth:570);
    }
}
