using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Worship;

public sealed partial class Stage
{
    private readonly string profile;
    private readonly LibrarySecrets vault;
    private readonly Func<LibraryAccess,ICloudSongs> storageFor;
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
            if (vault.Load() is {} saved) Attach(saved,new CloudLibrary(profile,library,saved.Primary,storageFor(saved.Primary)));
        }
        catch (Exception)
        {
            credentialProblem = true;
            cloudStatus = "Could not open the saved credential or library index. Reconnect to the same container.";
        }
    }
    private void Attach(LibraryKeys saved,CloudLibrary librarySync)
    {
        keys = saved;
        credentialProblem = false;
        cloud = librarySync;
        cloud.Updated += song =>
        {
            // Keep live sessions stable. Reload the local playlist on leaving a session.
            if (Online || disposed || !list.Items.Any(i=>i.Song.Id == song.Id)) return;
            list = list.Replace(song);
            refreshing = true;
        };
        nextSync = DateTime.UtcNow.AddSeconds(1);
    }

    private async Task SyncNow()
    {
        if (cloud is not {} sync || sync.Running || disposed) return;
        cloudStatus = "Syncing…";
        try
        {
            int changed = await sync.Sync(closing.Token);
            cloudStatus = $"Last sync {DateTime.Now:HH:mm}    •    {changed} updated    •    {sync.Pending} pending";
            if (sync.Skipped>0) cloudStatus += $"\nSkipped {sync.Skipped} unavailable or changing file(s). Sync again or check the library.";
            if (sync.RecoveredPlaylists>0) cloudStatus += $"\nKept {sync.RecoveredPlaylists} conflicting playlist(s) as local copies.";
            if (changed>0) { refreshBrowser?.Invoke(); refreshing=true; }
            nextSync = sync.Pending>sync.Conflicts ? DateTime.UtcNow.AddSeconds(30) : DateTime.UtcNow.AddMinutes(5);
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
                    if (!Online) { Persist(); Draw(); }
                }
            }
        }
    }

    private void SyncTick()
    {
        if (cloud == null || cloud.Running || disposed || modal.IsVisible || nextSync>DateTime.UtcNow) return;
        _ = SyncNow();
    }

    private static TextBlock Explanation(string value) => new()
    {
        Text = value, TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse("#405A73"),FontSize = 14
    };
    private static TextBox TokenEntry(string label) => new()
    {
        Watermark = label, PasswordChar = '●', MaxLength=8192, IsUndoEnabled=false
    };
    private void ConnectDialog()
    {
        if (localSync!=null) { Message("Leave local library sync before changing Azure credentials."); return; }
        if (cloud?.Running == true) { Message("Wait for sync to finish before changing credentials."); return; }
        var editor = TokenEntry("Editor SAS URL   •   Read, List, Write");
        var reader = TokenEntry("Musician SAS URL   •   Read and List only");
        var name = new TextBox { Watermark="Your name in song history (optional)",Text=cloud?.EditorName ?? "",MaxLength=60 };
        var result = Explanation(credentialProblem ? cloudStatus : "");
        var policy = new CheckBox { Content="I verified the stored policy permissions in Azure.", IsVisible=false };
        bool closed = false;
        async Task Check(bool connect)
        {
            LibraryKeys values;
            try
            {
                values = new LibraryKeys(editor.Text ?? "",reader.Text ?? "");
                if (cloud!=null && values.Primary.Container!=cloud.Container)
                    throw new InvalidOperationException("Disconnect before changing containers.");
                policy.IsVisible = values.Primary.Policy || values.Reader?.Policy==true;
                if (connect && policy.IsVisible && policy.IsChecked!=true)
                    throw new InvalidOperationException("Check that the editor policy excludes delete and the musician policy is read-only.");
            }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
            {
                result.Text = ex.Message;
                return;
            }
            result.Text = "Checking access without writing any songs…";
            try
            {
                var files = await storageFor(values.Primary).List(null,closing.Token);
                if (values.Editor!=null && values.Reader!=null)
                    await storageFor(values.Reader).List(null,closing.Token);
                if (closed) return;
                result.Text = $"List access confirmed for {files.Count} songs. No test files were written.";
                if (!connect) return;
            }
            catch (Exception ex) { result.Text = AzureSongs.Explain(ex); return; }
            if (!Install(values,name.Text ?? "")) return;
            CloseDialog();
            await SyncNow();
            if (!disposed && !modal.IsVisible) CloudDialog();
        }
        var form = new StackPanel { Spacing=10, Children =
        {
            Explanation(cloud==null
                ? "Paste a full Azure container SAS URL in either field. Use two distinct URLs to offer both roles. Existing personal songs stay private until you share them."
                : $"Connected to {cloud.Container}\nSaved URLs are hidden. Enter every URL you want to keep. Connecting replaces both roles."),
            Text("Edit shared songs",15,bold:true), editor, name,
            Text("Download only",15,bold:true),reader,
            Explanation("Anyone with the URL has its permissions. Use an HTTPS-only container SAS without delete access. Connecting saves the supplied credentials on this device and downloads shared songs."),
            policy,result,Row(TaskButton("Test access",()=>Check(false)),TaskButton("Connect and sync",()=>Check(true)))
        }};
        Dialog("Azure SAS settings",form,
            ()=>{ closed=true; editor.Text=reader.Text=""; });
    }

    private bool Install(LibraryKeys values,string name)
    {
        try
        {
            if (cloud?.Running==true || publisher?.SharesLibrary==true)
                throw new InvalidOperationException("Finish syncing and stop sharing access before changing credentials.");
            if (cloud is { Pending: >0 } && values.Editor==null)
                throw new InvalidOperationException("Sync pending edits before switching to read-only.");
            var sync = new CloudLibrary(profile,library,values.Primary,storageFor(values.Primary));
            sync.SetName(name);
            vault.Save(values);
            Attach(values,sync);
            return true;
        }
        catch (Exception ex)
        {
            Fail(ex is InvalidOperationException ? ex : new InvalidOperationException("Unable to save the library. Check local storage and credential access."));
            return false;
        }
    }

    private void CloudDialog()
    {
        if (cloud is not {} sync) { ConnectDialog(); return; }
        var panel = new StackPanel { Spacing=12 };
        panel.Children.Add(Text(sync.Container,15,bold:true));
        panel.Children.Add(Explanation((sync.CanWrite ? "Editor" : "Musician • Read only") +
            $"    /    {sync.Links.Count()} shared    /    {sync.Conflicts} to review\n"+cloudStatus));
        var manually = TaskButton("Sync now",async ()=>
        {
            var current = error;
            await SyncNow();
            if (!disposed && error == current) CloudDialog();
        },"arrows-clockwise");
        manually.IsEnabled = !sync.Running;
        var actions = Row(manually,Btn("Browse songs",()=>LibraryDialog(true),light:true));
        if (sync.CanWrite && localSync==null) actions.Children.Add(Btn("Share songs",()=>LibraryDialog(false,true),light:true));
        panel.Children.Add(actions);
        if (sync.Running)
            panel.Children.Add(Btn("Refresh status",CloudDialog,light:true));
        else
        {
            foreach (var item in sync.Links.Where(s=>s.NeedsReview))
            {
                if (!library.Songs.TryGetValue(item.LocalId,out var song)) continue;
                panel.Children.Add(Layout("Auto","*,Auto",(Text(song.Chart.Title,16,bold:true),0,0),
                    (TaskButton("Review changes",()=>Review(sync,item)),0,1)));
            }
            if (sync.Links.Any(s=>s.Archived))
                panel.Children.Add(Btn("Archived songs",()=>LibraryDialog(true,false,true),light:true));
            if (sync.CanWrite)
            {
                var author = new TextBox { Text=sync.EditorName,Watermark="Your name in version history",MaxLength=60 };
                panel.Children.Add(Layout("Auto","*,Auto",(author,0,0),
                    (Btn("Save name",()=>{ try { sync.SetName(author.Text ?? ""); CloudDialog(); } catch(Exception ex){ Fail(ex); } },light:true),0,1)));
            }
            panel.Children.Add(Explanation("Sync runs after edits and every five minutes while this app is open. Live playlists stay on their current charts until the session ends."));
            panel.Children.Add(Row(Btn("Replace credentials",ConnectDialog,light:true),
                Btn("Disconnect",()=>DisconnectDialog(sync),light:true)));
        }
        Dialog("Shared library",panel);
    }

    private void DisconnectDialog(CloudLibrary sync)
    {
        if (localSync!=null) { Message("Leave local library sync before disconnecting Azure."); return; }
        if (publisher?.SharesLibrary==true) { Message("Stop publishing library access first."); return; }
        Dialog("Disconnect shared library?",new StackPanel { Spacing=14, Children =
        {
            Explanation("Downloaded charts and playlists stay as personal copies. This removes the credentials from this profile. It does not revoke anyone else's access."),
            Row(Btn("Cancel",CloudDialog,light:true),Btn("Disconnect",()=>
            {
                try
                {
                    sync.Forget();
                    vault.Remove();
                    keys=null;
                    cloud=null;
                    cloudStatus="";
                    if (approvals.Mode is PublishMode.Musician or PublishMode.Editor)
                        approvals.SetPublishing(PublishMode.Playlist);
                    CloseDialog();
                }
                catch(Exception ex) { Fail(ex); }
            }))
        }});
    }

    private void ShareSongs(Guid[] ids)
    {
        if (cloud is not {} sync) return;
        if (localSync!=null) { Message("Leave local library sync before sharing songs with Azure."); return; }
        Dialog("Share songs?",new StackPanel { Spacing=14, Children =
        {
            Explanation($"Share {ids.Length} song(s) with everyone who has access to {sync.Container}? Their ChordPro text and future edits will sync. Your other data stays local."),
            Row(Btn("Cancel",()=>LibraryDialog(false,true),light:true),TaskButton("Share and sync",async ()=>
            {
                sync.Share(ids);
                var current=error;
                await SyncNow();
                if(!disposed && error==current) CloudDialog();
            }))
        }});
    }

    private void SongOptions(Song song)
    {
        if (cloud is not {} sync || sync.Find(song.Id) is not {} link) return;
        var panel = new StackPanel { Spacing=12 };
        panel.Children.Add(Explanation(link.Archived ? "Archived • Hidden from the main library" :
            link.NeedsReview ? "The shared copy has changed." : link.Pending ? "Waiting to sync" : "Shared song"));
        if (link.NeedsReview) panel.Children.Add(TaskButton("Review changes",()=>Review(sync,link)));
        panel.Children.Add(TaskButton("Version history",async ()=>
        {
            var current = error;
            var versions = await RemoteCall(()=>sync.History(song.Id,closing.Token));
            if (versions==null || current!=error) return;
            var items = new StackPanel { Spacing=10 };
            foreach (var version in versions.Where(v=>v.Version!=null).OrderByDescending(v=>v.Modified))
            {
                var when = version.Modified?.ToLocalTime().ToString("g");
                var desc = Text($"{when}   {version.Editor}"+(version.Archived?"   • Archived":""),15);
                items.Children.Add(Layout("Auto","*,Auto",(desc,0,0),(TaskButton("View",async ()=>
                {
                    var target = error;
                    var prior = await RemoteCall(()=>sync.Preview(version,closing.Token));
                    if (prior==null || target!=error) return;
                    var preview = new StackPanel { Spacing=10 };
                    preview.Children.Add(Explanation(prior.Source));
                    if (sync.CanWrite && !link.NeedsReview && !link.Pending && version.Tag!=link.Tag)
                        preview.Children.Insert(0,TaskButton("Restore as new version",async ()=>
                        {
                            sync.Restore(link,version,prior);
                            CloseDialog();
                            await SyncNow();
                        }));
                    Dialog("Song version • "+when,preview);
                }),0,1)));
            }
            if (items.Children.Count==0) items.Children.Add(Explanation("No versions available. Enable blob versioning on the Azure storage account to retain history."));
            Dialog("Version history",items);
        }));
        panel.Children.Add(Btn("Make private copy",()=>CopyDialog(song),light:true));
        if (sync.CanWrite && !link.NeedsReview)
            panel.Children.Add(TaskButton(link.Archived?"Unarchive":"Archive shared song",async ()=>
            {
                sync.Archive(song.Id,!link.Archived);
                CloseDialog();
                await SyncNow();
            }));
        Dialog(song.Chart.Title,panel);
    }

    private async Task<T?> RemoteCall<T>(Func<Task<T>> call) where T:class
    {
        var current = error;
        try { return await call(); }
        catch (Exception ex)
        {
            if (current==error && current!=null) current.Text=AzureSongs.Explain(ex);
            return null;
        }
    }

    private async Task Review(CloudLibrary sync,SongLink link)
    {
        var current=error;
        var remote = link.Conflict == null ? null : await RemoteCall(()=>sync.Preview(link.Conflict,closing.Token));
        if (disposed || current!=error || (!link.Missing && remote==null)) return;
        void Resolve(Resolution choice)
        {
            try
            {
                sync.Resolve(link,choice,remote);
                CloseDialog();
                _ = SyncNow();
            }
            catch(Exception ex){Fail(ex);}
        }
        var choices = Row(Btn(link.Missing ? "Keep locally" : "Keep both",()=>Resolve(Resolution.KeepBoth)));
        if (!link.Missing) choices.Children.Add(Btn("Use shared",()=>Resolve(Resolution.UseShared),light:true));
        if (sync.CanWrite) choices.Children.Add(Btn(link.Missing?"Recreate shared":"Replace shared",()=>Resolve(Resolution.ReplaceShared),light:true));
        var panel = new StackPanel { Spacing=12, Children={choices} };
        if (remote==null) panel.Children.Add(Explanation("The shared file is missing. Your local chart is intact."));
        else
        {
            panel.Children.Add(Explanation("Keep both saves your draft as a personal song and uses the shared version in the playlist."));
            panel.Children.Add(Text("Your version"+(link.Archived?" • Archived":""),16,bold:true));
            panel.Children.Add(Explanation(library.Songs[link.LocalId].Source));
            panel.Children.Add(Text("Shared version"+(link.Conflict?.Archived==true?" • Archived":""),16,bold:true));
            panel.Children.Add(Explanation(remote.Source));
        }
        Dialog("Review song changes",panel);
    }
}
