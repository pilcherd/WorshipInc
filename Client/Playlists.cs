using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Worship;

public sealed partial class Stage
{
    private void PlaylistDialog()
    {
        var book = library.Playlists;
        if (book.Warning != null)
        {
            Message(book.Warning);
            return;
        }

        var current = book.Active(named);
        var name = new TextBox { Watermark = UiStrings.PlaylistName, MaxLength = NamedPlaylist.MaxNameLength, Text = current?.List.Name ?? "" };
        AutomationProperties.SetName(name, UiStrings.PlaylistName);
        var privacy = new CheckBox { Content = UiStrings.Private, IsChecked = current?.LocalOnly == true };
        AutomationProperties.SetName(privacy, UiStrings.PrivatePlaylist);
        HoverHint.SetTip(privacy, UiStrings.PrivatePlaylistHint);
        var rows = new StackPanel { Spacing = 2 };
        var save = Btn(UiStrings.Save, SaveCurrent, UiStrings.SavePlaylist, icon: "floppy-disk");
        var hint = Explanation("");
        bool CanWrite(StoredPlaylist record) => record.Container == null ||
            cloud is { CanWrite: true } && record.Container == cloud.Container;
        bool SameName() => current != null && current.List.Name.Equals(name.Text?.Trim(), StringComparison.OrdinalIgnoreCase);
        void RefreshSave()
        {
            bool update = SameName();
            bool privateSongs = list.Items.Any(e => e.Song.IsPrivate || library.Songs.GetValueOrDefault(e.Song.Id)?.IsPrivate == true);
            privacy.IsEnabled = !privateSongs;
            if (privateSongs)
            {
                privacy.IsChecked = true;
            }

            bool local = privacy.IsChecked == true;
            bool needsCopy = local && update && (current!.Container != null || Online);
            save.Content = Caption("floppy-disk", update || current == null ? UiStrings.Save : UiStrings.SaveAsNew);
            bool readOnly = update && !CanWrite(current!);
            bool stale = update && book.Active(named)?.List.Reference != named;
            bool missing = list.Items.Any(e => !library.Songs.ContainsKey(e.Song.Id));
            save.IsEnabled = list.Items.Length > 0 && !string.IsNullOrWhiteSpace(name.Text) && !readOnly && !stale && !missing && !needsCopy;
            hint.Text = list.Items.Length == 0 ? UiStrings.PlaylistEmptyHint :
                missing ? UiStrings.SyncBeforeSavingPlaylist :
                needsCopy ? UiStrings.PrivatePlaylistNameHint :
                stale ? UiStrings.PlaylistChangedNotice :
                readOnly ? UiStrings.ReadOnlyPlaylistHint :
                local && Online ? UiStrings.PrivatePlaylistCopyHint :
                privateSongs ? UiStrings.PlaylistContainsPrivateSongs :
                local && update && !current!.LocalOnly ? UiStrings.StopSharingNotice :
                local ? UiStrings.PrivatePlaylistNotice :
                current?.LocalOnly == true ? UiStrings.PublicPlaylistHint :
                update ? UiStrings.SavePlaylistHint :
                SongCount(list.Items.Length) + " • " + UiStrings.SavesTheOrderKeysAndSelectedSection;
        }

        void SaveCurrent()
        {
            void Commit()
            {
                try
                {
                    bool local = privacy.IsChecked == true;
                    var doc = !local && SameName() && current?.Container != null
                        ? cloud!.UpdatePlaylist(named!, list)
                        : book.Save(name.Text ?? "", list, SameName() ? named : null, isPrivate: local);
                    // A private snapshot of a live session must never become the group's working list.
                    if (!Online || !local)
                    {
                        named = doc.Reference;
                    }

                    FinishPlaylistChange();
                }
                catch (Exception ex) { Fail(ex); }
            }

            if (privacy.IsChecked != true && SameName() && current?.Container != null && list.Items.Any(i => cloud?.Find(i.Song.Id) == null))
            {
                ConfirmPlaylist(UiStrings.ShareAddedSongsPrompt, UiStrings.SharedPlaylistNotice,
                    UiStrings.ShareAndSave, Commit);
            }
            else
            {
                Commit();
            }
        }

        void Refresh()
        {
            RefreshSave();
            rows.Children.Clear();
            foreach (var entry in book.Recent)
            {
                var doc = entry.List;
                bool selected = doc.Id == named?.Id;
                bool cloudList = entry.Container != null;
                bool personal = entry.LocalOnly || doc.Items.Any(i => library.Songs.GetValueOrDefault(i.Song)?.IsPrivate == true);
                var scope = cloudList ? entry.Pending ? "Azure • " + UiStrings.Pending : "Azure" : personal ? UiStrings.Private : UiStrings.Local;
                var heading = Text(doc.Name, 16, selected ? "#08786E" : "#192C41", true);
                HoverHint.SetTip(heading, doc.Name);
                var details = Text($"{SongCount(doc.Items.Length)}   •   {doc.Modified.ToLocalTime():d MMM yyyy, HH:mm}   •   {scope}", 13, "#536C84");
                var preview = Text(string.Join("   /   ", doc.Items.Take(8).Select(i => library.Songs.GetValueOrDefault(i.Song)?.Chart.Title ?? UiStrings.MissingSong)) +
                    (doc.Items.Length > 8 ? " …" : ""), 13, "#536C84");
                var description = new StackPanel { Spacing = 3, Margin = new(0, 0, 12, 0), Children = { heading, details, preview } };
                var actions = Row();
                if (!cloudList && !personal && cloud?.CanWrite == true && localSync == null)
                {
                    actions.Children.Add(Btn(UiStrings.Share, () => SharePlaylist(doc), UiStrings.SharePlaylist + " " + doc.Name, light: true, icon: "cloud"));
                }

                var open = Btn(UiStrings.Open, () => OpenPlaylist(doc), UiStrings.OpenPlaylist + " " + doc.Name, light: !selected, enabled: CanEdit && !(Online && personal));
                if (Online && personal)
                {
                    HoverHint.SetTip(open, UiStrings.LeaveTheGroupToOpenAPrivatePlaylist);
                }

                actions.Children.Add(open);
                if (CanWrite(entry))
                {
                    actions.Children.Add(Icon("trash", UiStrings.DeletePlaylist + " " + doc.Name, () => DeletePlaylist(entry)));
                }

                rows.Children.Add(new Border
                {
                    Background = selected ? Brush.Parse("#E6F7F3") : Brushes.Transparent,
                    CornerRadius = new(8),
                    Padding = new(12, 10),
                    Child = Layout("Auto", "*,Auto", (description, 0, 0), (actions, 0, 1))
                });
            }

            if (rows.Children.Count == 0)
            {
                rows.Children.Add(Explanation(UiStrings.NoSavedPlaylistsYet));
            }
        }

        var top = new StackPanel
        {
            Spacing = 9,
            Margin = new(0, 0, 0, 8),
            Children =
        {
            Text(UiStrings.CurrentPlaylist,15,bold:true),Layout("Auto","*,12,Auto,12,Auto",(name,0,0),(privacy,0,2),(save,0,4)),hint,
            new Border { Height=1,Background=Brush.Parse("#E2E9EF"),Margin=new(0,7) },
            Layout("Auto","*,Auto",(Text(UiStrings.SavedPlaylists,16,bold:true),0,0),(Text(UiStrings.LatestFirst,13,"#536C84"),0,1))
        }
        };
        if (!CanEdit)
        {
            top.Children.Add(Explanation(UiStrings.OpenPlaylistRequiresLead));
        }

        name.TextChanged += (_, _) => RefreshSave();
        privacy.IsCheckedChanged += (_, _) => RefreshSave();
        Refresh();
        Dialog(UiStrings.Playlists, Layout("Auto,*", "*", (top, 0, 0), (Scroll(rows), 1, 0)), () => refreshBrowser = null, scroll: false);
        refreshBrowser = Refresh;
    }

    private static string SongCount(int count) => Ui.Songs(count);

    private void FinishPlaylistChange()
    {
        CloseDialog();
        Persist();
        Draw();
        if (cloud?.Pending > 0)
        {
            nextSync = DateTime.UtcNow;
        }

        if (localSync != null)
        {
            Poll();
        }
    }

    private void ConfirmPlaylist(string title, string explanation, string action, Action confirm, bool danger = false)
    {
        var button = Btn(action, confirm);
        if (danger)
        {
            button.Classes.Add("danger");
        }

        Dialog(title, new StackPanel
        {
            Spacing = 16,
            Children =
        {
            Explanation(explanation),Row(Btn(UiStrings.Cancel,PlaylistDialog,light:true),button)
        }
        });
    }

    private void OpenPlaylist(NamedPlaylist doc)
    {
        void Open()
        {
            try
            {
                if (!CanEdit)
                {
                    throw new InvalidOperationException(UiStrings.TakeTheLeadToChangeThePlaylist);
                }

                var next = library.Playlists.Open(doc.Reference, forGroup: Online);
                if (Online)
                {
                    next.Validate();
                }

                CloseDialog();
                named = doc.Reference;
                Change(next);
            }
            catch (Exception ex) { Fail(ex); }
        }

        bool unsaved = list.Current != null && library.Playlists.Active(named)?.List.Matches(list) != true;
        if (unsaved || Online)
        {
            ConfirmPlaylist(UiStrings.OpenPlaylistPrompt, string.Format(Online ? UiStrings.ReplaceGroupPlaylistFormat : UiStrings.ReplacePlaylistFormat, doc.Name) +
                (unsaved ? " " + UiStrings.UnsavedPlaylistWarning : ""), UiStrings.OpenPlaylist, Open);
        }
        else
        {
            Open();
        }
    }

    private void DeletePlaylist(StoredPlaylist entry)
    {
        var doc = entry.List;
        var effect = entry.Container != null ? UiStrings.DeleteAzurePlaylistNotice :
            entry.LocalOnly ? UiStrings.ThisRemovesTheSavedCopyOnThisDevice : UiStrings.DeleteLocalPlaylistNotice;
        ConfirmPlaylist(UiStrings.DeleteSavedPlaylistPrompt, string.Format(UiStrings.DeletePlaylistFormat, doc.Name, effect),
            UiStrings.DeletePlaylist, () =>
            {
                try
                {
                    if (entry.Container != null)
                    {
                        cloud!.DeletePlaylist(doc.Reference);
                    }
                    else
                    {
                        library.Playlists.Delete(doc.Reference);
                    }

                    if (named?.Id == doc.Id)
                    {
                        named = null;
                    }

                    FinishPlaylistChange();
                    if (!modal.IsVisible)
                    {
                        PlaylistDialog();
                    }
                }
                catch (Exception ex) { Fail(ex); }
            }, true);
    }

    private void SharePlaylist(NamedPlaylist doc)
    {
        ConfirmPlaylist(UiStrings.SharePlaylistPrompt, string.Format(UiStrings.ShareAzurePlaylistFormat, doc.Name),
            UiStrings.SharePlaylist, () =>
            {
                try
                {
                    cloud!.SharePlaylist(doc.Reference);
                    FinishPlaylistChange();
                }
                catch (Exception ex) { Fail(ex); }
            });
    }
}
