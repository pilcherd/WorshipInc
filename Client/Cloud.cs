using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Worship;

public sealed partial class Stage
{
    private const int MaxEditorNameLength = 60;

    private readonly string profile;
    private readonly LibrarySecrets vault;
    private readonly Func<LibraryAccess, ICloudSongs> storageFor;
    private readonly CancellationTokenSource closing = new();
    private CloudLibrary? cloud;
    private LibraryKeys? keys;
    private string cloudStatus = "";
    private DateTime nextSync;
    private bool refreshing;
    private bool credentialProblem;

    private void OpenLibrary()
    {
        try
        {
            if (vault.Load() is { } saved)
            {
                Attach(saved, new CloudLibrary(profile, library, saved.Primary, storageFor(saved.Primary)));
            }
        }
        catch (Exception)
        {
            credentialProblem = true;
            cloudStatus = UiStrings.CloudOpenFailed;
        }
    }

    private void Attach(LibraryKeys saved, CloudLibrary librarySync)
    {
        keys = saved;
        credentialProblem = false;
        cloud = librarySync;
        cloud.Updated += song =>
        {
            // Keep live sessions stable. Reload the local playlist on leaving a session.
            if (Online || disposed || !list.Items.Any(i => i.Song.Id == song.Id))
            {
                return;
            }

            list = list.Replace(song);
            refreshing = true;
        };
        nextSync = DateTime.UtcNow.AddSeconds(1);
    }

    private async Task SyncNow()
    {
        if (cloud is not { } sync || sync.Running || disposed)
        {
            return;
        }

        cloudStatus = UiStrings.Syncing;
        try
        {
            int changed = await sync.Sync(closing.Token);
            cloudStatus = $"{UiStrings.LastSync} {DateTime.Now:HH:mm} • {UiStrings.Updated} {changed} • {UiStrings.Pending} {sync.Pending}";
            if (sync.Skipped > 0)
            {
                cloudStatus += "\n" + string.Format(UiStrings.SkippedFilesFormat, sync.Skipped);
            }

            if (sync.RecoveredPlaylists > 0)
            {
                cloudStatus += "\n" + string.Format(UiStrings.RecoveredPlaylistsFormat, sync.RecoveredPlaylists);
            }

            if (changed > 0)
            {
                refreshBrowser?.Invoke();
                refreshing = true;
            }

            nextSync = sync.Pending > sync.Conflicts ? DateTime.UtcNow.AddSeconds(30) : DateTime.UtcNow.AddMinutes(5);
        }
        catch (Exception ex)
        {
            cloudStatus = AzureSongs.Explain(ex);
            nextSync = DateTime.UtcNow.AddMinutes(1);
        }
        finally
        {
            if (!disposed)
            {
                if (refreshing)
                {
                    refreshing = false;
                    if (!Online)
                    {
                        Persist();
                        Draw();
                    }
                }
            }
        }
    }

    private void SyncTick()
    {
        if (cloud == null || cloud.Running || disposed || modal.IsVisible || nextSync > DateTime.UtcNow)
        {
            return;
        }

        _ = SyncNow();
    }

    private static TextBlock Explanation(string value) => new()
    {
        Text = value,
        TextWrapping = TextWrapping.Wrap,
        Foreground = Brush.Parse("#405A73"),
        FontSize = 14
    };

    private static TextBox TokenEntry(string label) => new()
    {
        Watermark = label,
        PasswordChar = '●',
        MaxLength = LibraryAccess.MaxUrlLength,
        IsUndoEnabled = false
    };

    private void ConnectDialog()
    {
        if (localSync != null)
        {
            Message(UiStrings.LeaveSyncBeforeChangingCredentials);
            return;
        }

        if (cloud?.Running == true)
        {
            Message(UiStrings.WaitBeforeChangingCredentials);
            return;
        }

        var editor = TokenEntry(UiStrings.EditorSASURLReadListWrite);
        var reader = TokenEntry(UiStrings.MusicianSASURLReadAndListOnly);
        var name = new TextBox { Watermark = UiStrings.YourNameInVersionHistory, Text = cloud?.EditorName ?? "", MaxLength = MaxEditorNameLength };
        var result = Explanation(credentialProblem ? cloudStatus : "");
        var policy = new CheckBox { Content = UiStrings.AzurePolicyVerified, IsVisible = false };
        bool closed = false;
        async Task Check(bool connect)
        {
            LibraryKeys values;
            try
            {
                values = new LibraryKeys(editor.Text ?? "", reader.Text ?? "");
                if (cloud != null && values.Primary.Container != cloud.Container)
                {
                    throw new InvalidOperationException(UiStrings.DisconnectBeforeChangingContainers);
                }

                policy.IsVisible = values.Primary.Policy || values.Reader?.Policy == true;
                if (connect && policy.IsVisible && policy.IsChecked != true)
                {
                    throw new InvalidOperationException(UiStrings.AzurePolicyHint);
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
            {
                result.Text = ex.Message;
                return;
            }

            result.Text = UiStrings.CheckingAccessWithoutWritingAnySongs;
            try
            {
                var files = await storageFor(values.Primary).List(null, closing.Token);
                if (values.Editor != null && values.Reader != null)
                {
                    await storageFor(values.Reader).List(null, closing.Token);
                }

                if (closed)
                {
                    return;
                }

                result.Text = UiStrings.AccessConfirmedNoFilesWritten + " " + Ui.Songs(files.Count);
                if (!connect)
                {
                    return;
                }
            }
            catch (Exception ex) { result.Text = AzureSongs.Explain(ex); return; }
            if (!Install(values, name.Text ?? ""))
            {
                return;
            }

            CloseDialog();
            await SyncNow();
            if (!disposed && !modal.IsVisible)
            {
                CloudDialog();
            }
        }

        var form = new StackPanel
        {
            Spacing = 10,
            Children =
        {
            Explanation(cloud==null
                ? UiStrings.PasteAFullAzureContainerSASURLInEitherFieldUseTwoDistinctURLsToOfferBothRolesExistingPersonalSongsStayPrivateUntilYouShareThem
                : string.Format(UiStrings.ConnectedLibraryFormat,cloud.Container)),
            Text(UiStrings.EditSharedSongs,15,bold:true), editor, name,
            Text(UiStrings.DownloadOnly,15,bold:true),reader,
            Explanation(UiStrings.AzurePermissionsNotice),
            policy,result,Row(TaskButton(UiStrings.TestAccess,()=>Check(false)),TaskButton(UiStrings.ConnectAndSync,()=>Check(true)))
        }
        };
        Dialog(UiStrings.AzureSASSettings, form,
            () => { closed = true; editor.Text = reader.Text = ""; });
    }

    private bool Install(LibraryKeys values, string name)
    {
        try
        {
            if (cloud?.Running == true || publisher?.SharesLibrary == true)
            {
                throw new InvalidOperationException(UiStrings.StopSharingBeforeChangingCredentials);
            }

            if (cloud is { Pending: > 0 } && values.Editor == null)
            {
                throw new InvalidOperationException(UiStrings.SyncBeforeReadOnly);
            }

            var sync = new CloudLibrary(profile, library, values.Primary, storageFor(values.Primary));
            sync.SetName(name);
            vault.Save(values);
            Attach(values, sync);
            return true;
        }
        catch (Exception ex)
        {
            Fail(ex is InvalidOperationException ? ex : new InvalidOperationException(UiStrings.CloudSaveFailed));
            return false;
        }
    }

    private void CloudDialog()
    {
        if (cloud is not { } sync)
        {
            ConnectDialog();
            return;
        }

        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(Text(sync.Container, 15, bold: true));
        panel.Children.Add(Explanation((sync.CanWrite ? UiStrings.Editor : UiStrings.MusicianReadOnly) +
            $"    /    {UiStrings.Shared} {sync.Links.Count()}    /    {UiStrings.ReviewChanges} {sync.Conflicts}\n" + cloudStatus));
        var manually = TaskButton(UiStrings.SyncNow, async () =>
        {
            var current = error;
            await SyncNow();
            if (!disposed && error == current)
            {
                CloudDialog();
            }
        }, "arrows-clockwise");
        manually.IsEnabled = !sync.Running;
        var actions = Actions(manually, Btn(UiStrings.BrowseSongs, () => LibraryDialog(true), light: true));
        if (sync.CanWrite && localSync == null)
        {
            actions.Children.Add(Btn(UiStrings.ShareSongs, () => LibraryDialog(false, true), light: true));
        }

        panel.Children.Add(actions);
        if (sync.Running)
        {
            panel.Children.Add(Btn(UiStrings.RefreshStatus, CloudDialog, light: true));
        }
        else
        {
            foreach (var item in sync.Links.Where(s => s.NeedsReview))
            {
                if (!library.Songs.TryGetValue(item.LocalId, out var song))
                {
                    continue;
                }

                panel.Children.Add(Layout("Auto", "*,Auto", (Text(song.Chart.Title, 16, bold: true), 0, 0),
                    (TaskButton(UiStrings.ReviewChanges, () => Review(sync, item)), 0, 1)));
            }

            if (sync.Links.Any(s => s.Archived))
            {
                panel.Children.Add(Btn(UiStrings.ArchivedSongs, () => LibraryDialog(true, false, true), light: true));
            }

            if (sync.CanWrite)
            {
                var author = new TextBox { Text = sync.EditorName, Watermark = UiStrings.YourNameInSongHistoryOptional, MaxLength = MaxEditorNameLength };
                panel.Children.Add(Layout("Auto", "*,Auto", (author, 0, 0),
                    (Btn(UiStrings.SaveName, () => { try { sync.SetName(author.Text ?? ""); CloudDialog(); } catch (Exception ex) { Fail(ex); } }, light: true), 0, 1)));
            }

            panel.Children.Add(Explanation(UiStrings.SyncScheduleHint));
            panel.Children.Add(Actions(Btn(UiStrings.ReplaceCredentials, ConnectDialog, light: true),
                Btn(UiStrings.Disconnect, () => DisconnectDialog(sync), light: true)));
        }

        Dialog(UiStrings.SharedLibrary, panel);
    }

    private void DisconnectDialog(CloudLibrary sync)
    {
        if (localSync != null)
        {
            Message(UiStrings.LeaveSyncBeforeDisconnecting);
            return;
        }

        if (publisher?.SharesLibrary == true)
        {
            Message(UiStrings.StopPublishingLibraryAccessFirst);
            return;
        }

        Dialog(UiStrings.DisconnectSharedLibraryPrompt, new StackPanel
        {
            Spacing = 14,
            Children =
        {
            Explanation(UiStrings.DisconnectLibraryNotice),
            Row(Btn(UiStrings.Cancel,CloudDialog,light:true),Btn(UiStrings.Disconnect,()=>
            {
                try
                {
                    sync.Forget();
                    vault.Remove();
                    keys=null;
                    cloud=null;
                    cloudStatus="";
                    if (approvals.Mode is PublishMode.Musician or PublishMode.Editor) { approvals.SetPublishing(PublishMode.Playlist); } CloseDialog();
                }
                catch(Exception ex) { Fail(ex); }
            }))
        }
        });
    }

    private void ShareSongs(Guid[] ids)
    {
        if (cloud is not { } sync)
        {
            return;
        }

        if (localSync != null)
        {
            Message(UiStrings.LeaveSyncBeforeSharing);
            return;
        }

        Dialog(UiStrings.ShareSongsPrompt, new StackPanel
        {
            Spacing = 14,
            Children =
        {
            Explanation(string.Format(UiStrings.ShareAzureSongsFormat,ids.Length,sync.Container)),
            Row(Btn(UiStrings.Cancel,()=>LibraryDialog(false,true),light:true),TaskButton(UiStrings.ShareAndSync,async ()=>
            {
                sync.Share(ids);
                var current=error;
                await SyncNow();
                if(!disposed && error==current) { CloudDialog(); } }))
        }
        });
    }

    private void SongOptions(Song song)
    {
        if (cloud is not { } sync || sync.Find(song.Id) is not { } link)
        {
            return;
        }

        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(Explanation(link.Archived ? UiStrings.ArchivedHiddenFromTheMainLibrary :
            link.NeedsReview ? UiStrings.TheSharedCopyHasChanged : link.Pending ? UiStrings.WaitingToSync : UiStrings.SharedSong));
        if (link.NeedsReview)
        {
            panel.Children.Add(TaskButton(UiStrings.ReviewChanges, () => Review(sync, link)));
        }

        panel.Children.Add(TaskButton(UiStrings.VersionHistory, async () =>
        {
            var current = error;
            var versions = await RemoteCall(() => sync.History(song.Id, closing.Token));
            if (versions == null || current != error)
            {
                return;
            }

            var items = new StackPanel { Spacing = 10 };
            foreach (var version in versions.Where(v => v.Version != null).OrderByDescending(v => v.Modified))
            {
                var when = version.Modified?.ToLocalTime().ToString("g");
                var desc = Text($"{when}   {version.Editor}" + (version.Archived ? "   • " + UiStrings.Archived : ""), 15);
                items.Children.Add(Layout("Auto", "*,Auto", (desc, 0, 0), (TaskButton(UiStrings.View, async () =>
                {
                    var target = error;
                    var prior = await RemoteCall(() => sync.Preview(version, closing.Token));
                    if (prior == null || target != error)
                    {
                        return;
                    }

                    var preview = new StackPanel { Spacing = 10 };
                    preview.Children.Add(Explanation(prior.Source));
                    if (sync.CanWrite && !link.NeedsReview && !link.Pending && version.Tag != link.Tag)
                    {
                        preview.Children.Insert(0, TaskButton(UiStrings.RestoreAsNewVersion, async () =>
                        {
                            sync.Restore(link, version, prior);
                            CloseDialog();
                            await SyncNow();
                        }));
                    }

                    Dialog(UiStrings.VersionHistory + " • " + when, preview);
                }), 0, 1)));
            }

            if (items.Children.Count == 0)
            {
                items.Children.Add(Explanation(UiStrings.NoVersionsHint));
            }

            Dialog(UiStrings.VersionHistory, items);
        }));
        panel.Children.Add(Btn(UiStrings.MakePrivateCopy, () => CopyDialog(song), light: true));
        if (sync.CanWrite && !link.NeedsReview)
        {
            panel.Children.Add(TaskButton(link.Archived ? UiStrings.Unarchive : UiStrings.ArchiveSharedSong, async () =>
            {
                sync.Archive(song.Id, !link.Archived);
                CloseDialog();
                await SyncNow();
            }));
        }

        Dialog(song.Chart.Title, panel);
    }

    private async Task<T?> RemoteCall<T>(Func<Task<T>> call) where T : class
    {
        var current = error;
        try
        {
            return await call();
        }
        catch (Exception ex)
        {
            if (current == error && current != null)
            {
                current.Text = AzureSongs.Explain(ex);
            }

            return null;
        }
    }

    private async Task Review(CloudLibrary sync, SongLink link)
    {
        var current = error;
        var remote = link.Conflict == null ? null : await RemoteCall(() => sync.Preview(link.Conflict, closing.Token));
        if (disposed || current != error || (!link.Missing && remote == null))
        {
            return;
        }

        void Resolve(Resolution choice)
        {
            try
            {
                sync.Resolve(link, choice, remote);
                CloseDialog();
                _ = SyncNow();
            }
            catch (Exception ex) { Fail(ex); }
        }

        var choices = Actions(Btn(link.Missing ? UiStrings.KeepLocally : UiStrings.KeepBoth, () => Resolve(Resolution.KeepBoth)));
        if (!link.Missing)
        {
            choices.Children.Add(Btn(UiStrings.UseShared, () => Resolve(Resolution.UseShared), light: true));
        }

        if (sync.CanWrite)
        {
            choices.Children.Add(Btn(link.Missing ? UiStrings.RecreateShared : UiStrings.ReplaceShared, () => Resolve(Resolution.ReplaceShared), light: true));
        }

        var panel = new StackPanel { Spacing = 12, Children = { choices } };
        if (remote == null)
        {
            panel.Children.Add(Explanation(UiStrings.SharedFileMissing));
        }
        else
        {
            panel.Children.Add(Explanation(UiStrings.KeepBothHint));
            panel.Children.Add(Text(UiStrings.YourVersion + (link.Archived ? " • Archived" : ""), 16, bold: true));
            panel.Children.Add(Explanation(library.Songs[link.LocalId].Source));
            panel.Children.Add(Text(UiStrings.SharedVersion + (link.Conflict?.Archived == true ? " • Archived" : ""), 16, bold: true));
            panel.Children.Add(Explanation(remote.Source));
        }

        Dialog(UiStrings.ReviewSongChanges, panel);
    }
}
