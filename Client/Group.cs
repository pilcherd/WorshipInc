using System.Net;
using System.Net.Sockets;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Worship;

public sealed partial class Stage
{
    private Publisher? publisher;
    private readonly ApprovedDevices approvals;

    internal int? PublisherPort => publisher?.Port;

    private Action? denyJoin;

    // Keep join requests separate from the current dialog so drafts survive an interruption.
    private async Task<bool> ApproveJoin(JoinRequest request, CancellationToken token)
    {
        var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(() =>
        {
            if (disposed || token.IsCancellationRequested || publisher == null)
            {
                decision.TrySetResult(false);
                return;
            }

            var overlay = new Border { Background = Brush.Parse("#9D09172A") };
            var remember = new CheckBox
            {
                Content = UiStrings.RememberThisDeviceForThisAccess,
                IsChecked = true,
                IsVisible = request.Fingerprint != null
            };
            CancellationTokenRegistration registration = default;
            var previous = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            void Finish(bool allow)
            {
                if (decision.Task.IsCompleted)
                {
                    return;
                }

                allow = allow && !token.IsCancellationRequested;
                string? warning = null;
                if (allow && remember.IsChecked == true && request.Fingerprint != null)
                {
                    try
                    {
                        approvals.Remember(request);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        warning = UiStrings.CouldNotRememberDevice;
                    }
                }

                decision.TrySetResult(allow);
                registration.Dispose();
                root.Children.Remove(overlay);
                denyJoin = null;
                modal.IsEnabled = true;
                surface.IsEnabled = !modal.IsVisible;
                previous?.Focus();
                if (warning != null)
                {
                    Fail(new IOException(warning));
                }
            }

            var deny = Btn(UiStrings.Deny, () => Finish(false), light: true);
            var buttons = Row(deny, Btn(UiStrings.AllowJoin, () => Finish(true)));
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            overlay.Child = new Border
            {
                Background = Brushes.White,
                Padding = new(20),
                CornerRadius = new(14),
                MaxWidth = 420,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new(16),
                Child = new StackPanel
                {
                    Spacing = 10,
                    Children ={
                    Text(UiStrings.AllowThisDeviceToJoinPrompt,20,bold:true),
                    Explanation($"{Ui.Device(request.Device)}  •  {request.Address}"),
                    Explanation(Ui.Access(request.Access)+(request.Container==null ? "" : "\n"+request.Container)),
                    remember,buttons
                }
                }
            };
            modal.IsEnabled = surface.IsEnabled = false;
            root.Children.Add(overlay);
            denyJoin = () => Finish(false);
            deny.Focus();
            registration = token.Register(() => Dispatcher.UIThread.Post(() => Finish(false)));
        });
        return await decision.Task.ConfigureAwait(false);
    }

    private PlaylistAdvertisement? advertisement;
    private TextBlock? groupLabel, groupHeading, addressLabel;

    internal void ResumePublishing() => advertisement?.Resume();

    private Peer? peer;
    private LocalSync? localSync;
    private bool restorePersonalList;
    private string localStatus = "";
    private TextBlock? syncLabel;
    private TextBlock? playlistLabel;
    private Action? refreshBrowser;
    private Playlist? shared;
    private ProjectorState? projectorState;
    private long version;
    private bool leading, following, exchanging;
    private bool live, refreshPending;
    private string leader = "", notice = "";
    private bool songsOnly;

    private bool Connected => publisher != null || peer != null;

    // Only playlist sessions own the on-screen selection and projector.
    private bool Online => Connected && !songsOnly;

    private bool FollowingLeader => following && !leading && leader.Length != 0;

    private bool CanEdit => !Online || leading;

    private bool sharedEditing;
    private readonly Queue<(Request Request, Action? Done)> pendingRows = new();

    internal bool ExchangeIdle => !exchanging && pending == null && pendingRows.Count == 0;

    internal long GroupVersion => version;

    private void ModifyPlaylist(PlaylistAction kind, Song? song = null, Action? done = null)
    {
        if (kind == PlaylistAction.Add && (song == null || (Online && song.IsPrivate)))
        {
            return;
        }

        if (!Online)
        {
            Change(kind switch
            {
                PlaylistAction.Add => list.Add(song!),
                PlaylistAction.Up => list.Move(-1),
                PlaylistAction.Down => list.Move(1),
                PlaylistAction.Remove => list.Remove(),
                PlaylistAction.Clear => new([]),
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            });
            done?.Invoke();
            return;
        }

        if (!sharedEditing)
        {
            Fail(new InvalidOperationException(UiStrings.UpdatePublisherForEditing));
            return;
        }

        var edit = new PlaylistChange(kind, list.Current?.RowId ?? Guid.Empty, song);
        Send(new(null, version, Modify: edit), done);
    }

    private void Persist()
    {
        try
        {
            bool personal = (peer != null && !songsOnly) || restorePersonalList;
            library.Save(personal ? library.Last : shared ?? list, chords, personal ? library.LastNamed : named);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Fail(ex); }
    }

    private enum NavigationAction
    {
        None, Song, Verse
    }

    private void Change(Playlist next, NavigationAction action = NavigationAction.None, int lineStart = 0)
    {
        var before = list;
        bool navigation = action != NavigationAction.None;
        if (next.Items.Length == 0)
        {
            named = null;
        }

        if (Driving && navigation)
        {
            // A playlist row has a starting section for navigation. Only an
            // explicit verse action may send that section to the audience.
            if (action == NavigationAction.Verse || next != before || projectionSelection == null)
            {
                projectionSelection = ProjectionCue.From(next, wholeSong: action == NavigationAction.Song);
                if (action == NavigationAction.Verse && projectionSelection != null)
                {
                    projectionSelection = projectionSelection with
                    {
                        LineStart = lineStart,
                        LineCount = display.LinesPerSlide
                    };
                }
            }

            showLogo = false;
        }
        else if (projectionSelection?.Resolve(next) == null)
        {
            projectionSelection = null;
        }

        if (!Online)
        {
            list = next;
            if (navigation)
            {
                RefreshSelection(before);
            }
            else
            {
                Draw();
            }

            Persist();
            return;
        }

        if (next.Items.Any(e => e.Song.IsPrivate))
        {
            Message(UiStrings.PrivateSongRestriction);
            return;
        }

        if (!leading)
        {
            if (!navigation)
            {
                return;
            }

            // A local glance at another song does not change the Follow toggle.
            list = next;
            RefreshSelection(before);
            if (projectorState?.Mine == true)
            {
                RefreshLive();
            }

            return;
        }

        if (navigation && live)
        {
            list = next;
            RefreshSelection(before);
            Send(new(null, version, Select: Selection.From(next)));
            return;
        }

        Send(new(null, version, Edit: next));
    }

    // Live cues bypass the library batch timer. A wake arriving during an
    // exchange must still be processed when the current response completes.
    private void RefreshLive()
    {
        if (!Online || disposed)
        {
            return;
        }

        if (exchanging)
        {
            refreshPending = true;
        }
        else
        {
            Send(new(null, version));
        }
    }

    private void Poll()
    {
        if (Connected && !exchanging)
        {
            Send(new(null, version, Sync: localSync?.Request()));
        }
    }

    private static bool ChangesKey(Request request) =>
        request.Modify?.Kind is PlaylistAction.RaiseKey or PlaylistAction.LowerKey;

    private async void Send(Request request, Action? done = null)
    {
        var connection = peer;
        if (exchanging)
        {
            if (request.Modify != null)
            {
                pendingRows.Enqueue((request, done));
            }
            else if (request.ControlProjector != null)
            {
                pending = (pending ?? request) with
                {
                    ControlProjector = request.ControlProjector
                };
            }
            else if (request.Edit != null || request.Select != null || request.Take || request.Release)
            {
                pending = request with
                {
                    ControlProjector = pending?.ControlProjector
                };
            }

            return;
        }

        exchanging = true;
        try
        {
            if (request.ControlProjector == true && FollowingLeader)
            {
                PrepareFollowedSong();
            }

            if (request.ControlProjector == true || projectorState?.Mine == true)
            {
                request = request with
                {
                    Cue = request.ControlProjector == false ? null : OutputCue
                };
            }

            Reply result;
            if (publisher != null)
            {
                result = publisher.Local(request with
                {
                    Live = true
                });
            }
            else if (connection != null)
            {
                result = await connection.Exchange(request);
            }
            else
            {
                return;
            }

            if (connection != peer || disposed)
            {
                return;
            }

            // The publisher may have accepted a takeover while this leader's
            // last click was in flight. Apply its authoritative reply silently.
            bool superseded = leading && !result.Leading && result.Leader.Length != 0 && result.Error != null &&
                (request.Select != null || request.Edit != null || ChangesKey(request));
            Receive(superseded ? result with
            {
                Error = null
            } : result);
            if (result.Error == null)
            {
                done?.Invoke();
            }
        }
        catch (Exception ex)
        {
            if (connection != peer || disposed)
            {
                return;
            }

            // The sidebar returns to Play together. Never interrupt the song or
            // replace an open dialog with a transport error when a session ends.
            System.Diagnostics.Debug.WriteLine($"Group disconnected. {ex.Message}");
            StopGroup();
            Draw();
        }
        finally
        {
            exchanging = false;
            if (pending is { } queued)
            {
                pending = null;
                if (Online && connection == peer)
                {
                    if (queued.Select != null)
                    {
                        queued = queued with
                        {
                            Version = version
                        };
                    }

                    Send(queued);
                }
            }
            else if (connection == peer && Online && pendingRows.TryDequeue(out var row))
            {
                Send(row.Request, row.Done);
            }
            else if (refreshPending && connection == peer)
            {
                refreshPending = false;
                RefreshLive();
            }
        }
    }

    private Request? pending;

    private void Receive(Reply reply)
    {
        var before = list;
        var previousProjector = projectorState;
        live = reply.Live;
        sharedEditing = reply.SharedEditing;
        projectorState = reply.Projector;
        if (!songsOnly && projectorState?.Mine != true)
        {
            projectionSelection = null;
        }

        if (reply.Error != null)
        {
            Fail(new InvalidOperationException(Ui.GroupError(reply.Error)));
        }

        if (reply.Sync is { } page && localSync is { } sync)
        {
            sync.Receive(page);
            var status = sync.Ready ? UiStrings.LocalLibrary + " • " + Ui.Songs(sync.Count) : UiStrings.SyncingLibrary + " " + sync.Count;
            if (sync.Conflicts > 0)
            {
                status += "\n" + string.Format(UiStrings.PrivateConflictsFormat, sync.Conflicts);
            }

            bool changed = localStatus != status;
            localStatus = status;
            if (page.Changes.Length > 0 || page.Playlists.Changes.Length > 0 || changed)
            {
                refreshBrowser?.Invoke();
            }

            // A large library arrives in batches. Leave the live sheet, focus and
            // playlist scroll position alone when only the sync counters change.
            if (changed && syncLabel != null)
            {
                syncLabel.Text = status;
            }

            if (page.Playlists.Changes.Length > 0 && playlistLabel != null)
            {
                UpdatePlaylistLabel(playlistLabel);
            }
        }

        if (songsOnly)
        {
            version = reply.Version;
            if (reply.Sync is { } updates)
            {
                foreach (var change in updates.Changes)
                {
                    if (library.Songs.TryGetValue(change.Song.Id, out var song) &&
                        list.Items.Any(e => e.Song.Id == song.Id && e.Song.Source != song.Source))
                    {
                        Change(list.Replace(song));
                    }
                }
            }

            return;
        }

        bool controlsChanged = previousProjector?.Controller != projectorState?.Controller ||
            previousProjector?.Mine != projectorState?.Mine;
        var incoming = reply.List ?? (shared != null ? reply.Selection?.Apply(shared) : null);
        if (incoming == null)
        {
            if (controlsChanged)
            {
                Draw();
            }
            else if (previousProjector != projectorState)
            {
                RefreshProjection();
            }

            return;
        }

        bool firstList = shared == null;
        bool roleChanged = firstList || leading != reply.Leading || leader != reply.Leader;
        if (leading && !reply.Leading)
        {
            if (reply.Leader.Length != 0)
            {
                following = true;
            }

            // Discard queued leader commands. Projector control and ordinary
            // playlist edits remain valid regardless of who leads.
            if (pending is { Take: false } queued)
            {
                pending = queued.ControlProjector is bool control
                    ? new(null, reply.Version, ControlProjector: control) : null;
            }

            for (int i = pendingRows.Count; i > 0; i--)
            {
                var row = pendingRows.Dequeue();
                if (!ChangesKey(row.Request))
                {
                    pendingRows.Enqueue(row);
                }
            }
        }

        if (reply.Leading)
        {
            following = false;
        }

        // Older publishers send a new array for every click. Compare the wire
        // fields only, since Song also holds local lazy parsing/search caches.
        if (incoming.Items != before.Items && SameEntries(before.Items, incoming.Items))
        {
            incoming = incoming with
            {
                Items = before.Items
            };
        }

        version = reply.Version;
        leading = reply.Leading;
        leader = reply.Leader;
        if (!leading && shared != null && shared.Items != incoming.Items &&
            !shared.Items.Select(i => i.Song.Id).SequenceEqual(incoming.Items.Select(i => i.Song.Id)))
        {
            named = null;
        }

        bool sameCue = shared != null && shared.Current?.RowId == incoming.Current?.RowId &&
            shared.Part == incoming.Part && shared.SequenceStep == incoming.SequenceStep;
        shared = incoming;
        if (projectionSelection?.Resolve(incoming) == null)
        {
            projectionSelection = null;
        }

        if (pending?.Select != null && ((!leading && !pending.Take) || incoming.Items != before.Items || reply.Error != null))
        {
            pending = null;
        }

        if (leading && pending?.Select != null)
        {
            list = before; // A newer local click is already visible.
        }
        else if (firstList || leading)
        {
            list = incoming;
        }
        else if (FollowingLeader && (roleChanged || !sameCue || before.Items == incoming.Items))
        {
            FollowLeader(incoming);
        }
        else if (incoming.Items == before.Items && before.Held == incoming.Held)
        {
            list = before;
        }
        else
        {
            var local = before.Current;
            int index = local == null ? -1 : Array.FindIndex(incoming.Items, e => local.RowId == Guid.Empty
                ? e.Song.Id == local.Song.Id : e.RowId == local.RowId);
            list = index < 0 ? incoming : (incoming with
            {
                Held = null,
                Index = index,
                Part = before.Part,
                SequenceStep = before.SequenceStep
            }).Clamp();
        }

        // Send any changed or cleared projection immediately against the new version.
        if (projectorState is { Mine: true } mine && mine.Cue != OutputCue && reply.Error == null)
        {
            refreshPending = true;
        }

        if (publisher != null && (roleChanged || incoming.Items != before.Items))
        {
            foreach (var entry in incoming.Items)
            {
                if (!library.Songs.TryGetValue(entry.Song.Id, out var old))
                {
                    library.Store(entry.Song);
                }
                else if (old.Source != entry.Song.Source && localSync == null)
                {
                    notice = UiStrings.SharedSongDiffers;
                }
            }
        }

        if (controlsChanged || roleChanged || incoming.Items != before.Items || list.Held != before.Held)
        {
            Draw();
        }
        else
        {
            RefreshSelection(before);
        }

        if (publisher != null)
        {
            Persist();
        }
    }

    private static bool SameEntries(Entry[] a, Entry[] b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }

        for (int i = 0; i < a.Length; i++)
        {
            if (a[i].RowId != b[i].RowId || a[i].Shift != b[i].Shift || a[i].Song.Id != b[i].Song.Id ||
                a[i].Song.IsPrivate != b[i].Song.IsPrivate || a[i].Song.Source != b[i].Song.Source)
            {
                return false;
            }
        }

        return true;
    }

    private PublishMode PublishingMode => approvals.Mode switch
    {
        PublishMode.Library or PublishMode.Everything => approvals.Mode,
        PublishMode.Musician when keys?.Reader is { } reader && reader.Container == approvals.Container => PublishMode.Musician,
        PublishMode.Editor when keys?.Editor is { } editor && editor.Container == approvals.Container => PublishMode.Editor,
        _ => PublishMode.Playlist
    };

    private static string PublishLabel(PublishMode mode) => mode switch
    {
        PublishMode.Library => UiStrings.LibraryOnly,
        PublishMode.Everything => UiStrings.PlaylistLocalLibrary,
        PublishMode.Musician => UiStrings.PlaylistMusicianAccess,
        PublishMode.Editor => UiStrings.PlaylistEditorAccess,
        _ => UiStrings.PlaylistOnly
    };

    private string? PublishBlock => PublishingMode switch
    {
        PublishMode.Library or PublishMode.Everything when credentialProblem => UiStrings.ReconnectAzureBeforeSharingLocalSongs,
        _ when PublishingMode != PublishMode.Library && library.Playlists.Active(named)?.LocalOnly == true
            => UiStrings.CannotPublishPrivatePlaylist,
        _ => null
    };

    private void PublishingSettings()
    {
        var options = new StackPanel { Spacing = 10 };
        if (SingleView)
        {
            string current;
            try
            {
                current = approvals.TabletName();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Fail(ex); return; }
            var name = new TextBox { Text = current, MaxLength = ApprovedDevices.MaxPublisherNameBytes, Watermark = UiStrings.EGDavidsIPad };
            Avalonia.Automation.AutomationProperties.SetName(name, UiStrings.DeviceName);
            var save = Btn(UiStrings.SaveName, () =>
            {
                try
                {
                    approvals.RenameTablet(name.Text ?? "");
                    if (publisher != null)
                    {
                        Advertise(publisher);
                    }

                    Settings();
                }
                catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { Fail(ex); }
            });
            options.Children.Add(Text(UiStrings.DeviceName, 17, bold: true));
            options.Children.Add(Layout("Auto", "*,8,Auto", (name, 0, 0), (save, 0, 2)));
            options.Children.Add(Explanation(UiStrings.DeviceNameHint));
        }

        options.Children.Add(Explanation(UiStrings.PublishSettingsHint));
        void Option(PublishMode mode, bool enabled = true)
        {
            bool selected = mode == PublishingMode;
            var button = Btn(PublishLabel(mode), () =>
            {
                try
                {
                    approvals.SetPublishing(mode, mode is PublishMode.Musician or PublishMode.Editor ? keys?.Primary.Container : null);
                    if (!Connected)
                    {
                        Draw();
                    }

                    PublishingSettings();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Fail(ex); }
            }, light: !selected, enabled: enabled, icon: selected ? "check" : null);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            options.Children.Add(button);
        }

        Option(PublishMode.Playlist);
        Option(PublishMode.Library, !credentialProblem);
        Option(PublishMode.Everything, !credentialProblem);
        options.Children.Add(Explanation(UiStrings.LibrarySharingModesHint));
        if (credentialProblem)
        {
            options.Children.Add(Explanation(UiStrings.ReconnectBeforeSync));
        }

        if (keys != null)
        {
            options.Children.Add(Text(UiStrings.AzureLibrary, 17, bold: true));
            options.Children.Add(Explanation(keys.Primary.Container));
            if (keys.Reader != null)
            {
                Option(PublishMode.Musician);
            }

            if (keys.Editor != null)
            {
                Option(PublishMode.Editor);
            }

            options.Children.Add(Explanation(UiStrings.CredentialSharingNotice));
        }

        if (firewall is { Ready: false } accessCheck)
        {
            options.Children.Add(Explanation(accessCheck.Registration == null ? accessCheck.Message :
                UiStrings.FirewallWarning));
            options.Children.Add(TaskButton(UiStrings.CheckWindowsFirewall, () => CheckFirewall()));
        }

        Dialog(UiStrings.Publishing, options, back: Settings, maxWidth: 550);
    }

    private bool LocalEligible(Guid id) => cloud?.Find(id) == null;

    private string LocalInvite()
    {
        int count = library.Songs.Values.Count(s => !s.IsPrivate && LocalEligible(s.Id));
        return string.Format(songsOnly
            ? UiStrings.ExchangeLocalSongsFormat
            : UiStrings.ShareLocalLibraryFormat, count);
    }

    private void Publish()
    {
        if (Connected || PublishBlock != null)
        {
            return;
        }

        var mode = PublishingMode;
        CloseDialog();
        try
        {
            songsOnly = mode == PublishMode.Library;
            var access = mode switch
            {
                PublishMode.Musician => keys?.Reader,
                PublishMode.Editor => keys?.Editor,
                _ => null
            };
            if (songsOnly || mode == PublishMode.Everything)
            {
                localSync = new LocalSync(library, LocalEligible, songsOnly);
            }

            restorePersonalList = !songsOnly && list.Items.Any(e => e.Song.IsPrivate);
            if (restorePersonalList)
            {
                named = null;
            }

            publisher = new(list, access: access, localSongs: localSync?.PublicSongs, localPlaylists: localSync?.PublicPlaylists,
                approve: ApproveJoin, approvals: approvals, songsOnly: songsOnly);
            var host = publisher;
            host.Changed += () => Dispatcher.UIThread.Post(() => { if (publisher == host) { RefreshLive(); } });
            following = false;
            if (!songsOnly && localProjecting)
            {
                localProjecting = false;
                Send(new(null, version, ControlProjector: true));
            }
            else
            {
                Poll();
            }

            Advertise(host);
        }
        catch (Exception ex) { StopGroup(); Fail(ex); }
        // The initial local exchange already drew the shared playlist.
        if (!Online || version == 0)
        {
            Draw();
        }
    }

    private void Advertise(Publisher host)
    {
        var name = SingleView ? approvals.TabletName() : NearbyPublishers.ThisDevice;
        advertisement?.Dispose();
        advertisement = new PlaylistAdvertisement($"Worship Inc {name}-{host.Fingerprint}", host.Port,
            TimeProvider.System, Discovery.Create, LanAddress.Current);
        advertisement.Changed += () =>
        {
            UpdateGroupLabel();
            if (groupHeading != null)
            {
                groupHeading.Text = GroupStatus;
            }

            if (addressLabel != null)
            {
                addressLabel.Text = PublishingAddresses();
            }
        };
        advertisement.Start();
    }

    private void StopGroup()
    {
        if (!songsOnly)
        {
            projectionSelection = null;
            localProjecting = showLogo = false;
        }

        songsOnly = false;
        projectorState = null;
        advertisement?.Dispose();
        advertisement = null;
        publisher?.Dispose();
        publisher = null;
        peer?.Dispose();
        peer = null;
        localSync?.Dispose();
        localSync = null;
        localStatus = "";
        restorePersonalList = false;
        version = 0;
        shared = null;
        pending = null;
        pendingRows.Clear();
        sharedEditing = false;
        live = refreshPending = false;
        notice = "";
        following = leading = false;
        named = library.LastNamed;
        list = (library.Last with
        {
            Items = library.Last.Items.Select(i => library.Songs.TryGetValue(i.Song.Id, out var song) ?
                i with
                {
                    Song = song
                } : i).ToArray()
        }).Clamp();
        if (!disposed)
        {
            Persist();
        }
    }

    private string GroupStatus => advertisement?.Status ?? (songsOnly ? UiStrings.LibraryOnly : leading ? UiStrings.YoureLeading : leader.Length == 0 ?
        publisher != null ? UiStrings.Sharing : UiStrings.Joined : (following ? UiStrings.Following + " " : UiStrings.Browsing + "  /  ") + Ui.Leader(leader));

    private void UpdateGroupLabel()
    {
        if (full || groupLabel == null)
        {
            return;
        }

        // While browsing, the local sheet and the leader's cursor can be on different songs.
        var title = !following && !leading && leader.Length > 0 && advertisement?.Status == null
            ? shared?.Current?.Song.Chart.Title : null;
        var text = string.IsNullOrWhiteSpace(title) ? GroupStatus : title;
        if (groupLabel.Text == text)
        {
            return;
        }

        groupLabel.Text = text;
        HoverHint.SetTip(groupLabel, title);
    }

    private string PublishingAddresses() => publisher == null ? "" :
        (SingleView ? approvals.TabletName() + "\n" : "") + string.Join("\n", LanAddress.Current().Take(3)
        .Select(lan => $"{lan.Adapter}   {lan.Address}:{publisher.Port}").DefaultIfEmpty(UiStrings.WaitingForALocalNetwork));

    private void ToggleLead()
    {
        if (!Online)
        {
            return;
        }

        CloseDialog();
        Send(new(null, version, Take: !leading, Release: leading, Select: !leading && live ? Selection.From(list) : null));
    }

    private void FollowLeader(Playlist incoming)
    {
        if (!Driving)
        {
            list = incoming;
            return;
        }

        // The leader chooses the song. Only the projector operator chooses its verse.
        // Row identity distinguishes repeats without treating a reorder as a song change.
        if (list.Current?.RowId == incoming.Current?.RowId && list.Current?.Song.Id == incoming.Current?.Song.Id)
        {
            list = (incoming with
            {
                Part = list.Part,
                SequenceStep = list.SequenceStep
            }).Clamp();
            if (projectionSelection == null)
            {
                PrepareFollowedSong();
            }

            return;
        }

        list = incoming.AtStep(0);
        PrepareFollowedSong();
    }

    private void PrepareFollowedSong()
    {
        showLogo = false;
        projectionSelection = ProjectionCue.From(list, true);
    }

    private void ToggleFollow()
    {
        if (!Online || leading)
        {
            return;
        }

        CloseDialog();
        var before = list;
        var previousCue = OutputCue;
        following = !following;
        if (FollowingLeader && shared != null)
        {
            FollowLeader(shared);
        }

        RefreshSelection(before);
        if (Driving && previousCue != OutputCue)
        {
            RefreshLive();
        }
    }

    private void LeaveGroup()
    {
        CloseDialog();
        StopGroup();
        Draw();
    }

    private Border? groupDetails;

    private void ShowGroup(Action? back = null)
    {
        var body = new Border { Child = GroupPanel() };
        Dialog(UiStrings.PlayTogether, body, () => { groupDetails = null; syncLabel = groupHeading = addressLabel = null; }, back, maxWidth: 470);
        groupDetails = body;
    }

    private Control RoleButtons()
    {
        ToggleButton ToggleRole(string label, Action toggle)
        {
            var button = new ToggleButton
            {
                Content = label,
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                MinHeight = full ? 42 : 36,
                Padding = new(8, 3),
                CornerRadius = new(8)
            };
            button.Classes.Add("role");
            if (!full)
            {
                button.Classes.Add("sidebar");
            }

            button.Click += (_, _) => toggle();
            return button;
        }

        var lead = ToggleRole(UiStrings.Lead, ToggleLead);
        var follow = ToggleRole(UiStrings.Follow, ToggleFollow);
        follow.IsEnabled = !leading;
        void SetRole(ToggleButton button, bool active, string icon, string label, string command, string help)
        {
            button.IsChecked = active;
            button.Content = Row(Glyph(active ? "check" : icon, 16), new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            Avalonia.Automation.AutomationProperties.SetName(button, command);
            HoverHint.SetTip(button, help);
        }

        var leadAction = leading ? UiStrings.ReleaseLead : UiStrings.TakeLead;
        SetRole(lead, leading, "broadcast", UiStrings.Lead, leadAction, leadAction + " (Ctrl+L)");
        bool? wasFollowing = null;
        updateFollow = () =>
        {
            UpdateGroupLabel();
            if (wasFollowing == following)
            {
                return;
            }

            wasFollowing = following;
            var action = following ? UiStrings.Unfollow : UiStrings.Follow;
            var help = leading ? UiStrings.AutomaticFollowHint :
                (following ? UiStrings.StopFollowingTheLeader : UiStrings.FollowTheLeadersSongAndSection) + " (Ctrl+F)";
            SetRole(follow, following, "users-three", UiStrings.Follow, action, help);
        };
        updateFollow();
        return Layout("Auto", full ? "Auto,6,Auto" : "*,6,*", (lead, 0, 0), (follow, 0, 2));
    }

    private Control GroupBar()
    {
        var details = Btn("", () => ShowGroup(), UiStrings.GroupDetails);
        details.Classes.Add("night");
        details.HorizontalAlignment = HorizontalAlignment.Stretch;
        details.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var label = groupLabel = Text(GroupStatus, 13, "#FFFFFF", true);
        var symbol = Glyph(publisher != null ? "broadcast" : "users-three", 18, "#66E4D1");
        details.Content = Layout("*", "24,*", (symbol, 0, 0), (label, 0, 1));
        var leave = publisher != null ? Icon("stop-circle", UiStrings.StopSharing, LeaveGroup, night: true)
            : Icon("sign-out", UiStrings.Leave, LeaveGroup, night: true);
        foreach (var button in new[] { details, leave })
        {
            button.MinWidth = button.MinHeight = button.Height = 34;
            button.Padding = new(4, 1);
            if (button != details)
            {
                button.Margin = new(4, 0, 0, 0);
            }
        }

        var status = Layout("Auto", "*,Auto", (details, 0, 0), (leave, 0, 1));
        var bar = songsOnly ? status : Layout("Auto,6,Auto", "*", (status, 0, 0), (RoleButtons(), 2, 0));
        bar.Margin = new(0, 8, 0, 0);
        return bar;
    }

    private Control GroupPanel()
    {
        var panel = new StackPanel { Spacing = 9 };
        var actions = new WrapPanel();
        void Add(string label, Action run, bool light = false)
        {
            var button = Btn(label, run, light: light, icon: label == UiStrings.Leave ? "sign-out" : null);
            button.Margin = new(0, 2, 5, 2);
            button.Padding = new(9, 5);
            actions.Children.Add(button);
        }

        var heading = groupHeading = Text(Connected ? GroupStatus : UiStrings.PlayTogether, 15, bold: true);
        panel.Children.Add(Layout("Auto", "26,*", (Glyph("users-three", 20, "#08786E"), 0, 0), (heading, 0, 1)));
        if (!Connected)
        {
            var block = PublishBlock;
            var publish = Btn(UiStrings.Publish, Publish, enabled: block == null, icon: "broadcast");
            HoverHint.SetTip(publish, block ?? PublishLabel(PublishingMode));
            if (block != null)
            {
                panel.Children.Add(Explanation(block));
            }

            var join = Btn(UiStrings.Join, JoinDialog, light: true, icon: "sign-in");
            publish.HorizontalAlignment = join.HorizontalAlignment = HorizontalAlignment.Stretch;
            publish.Padding = join.Padding = new(4, 5);
            panel.Children.Add(sidebar < MinFullToolbarWidth && Ui.Language != "en"
                ? Layout("Auto,6,Auto", "*", (publish, 0, 0), (join, 2, 0))
                : Layout("Auto", "1.2*,6,*", (publish, 0, 0), (join, 0, 2)));
        }
        else
        {
            if (localSync != null)
            {
                panel.Children.Add(syncLabel = Explanation(localStatus.Length == 0 ? UiStrings.ConnectingLocalLibrary : localStatus));
            }

            if (publisher != null)
            {
                panel.Children.Add(Explanation(UiStrings.RememberedDevicesHint));
                addressLabel = Text(PublishingAddresses(), 13);
                addressLabel.TextWrapping = TextWrapping.Wrap;
                panel.Children.Add(addressLabel);
            }

            if (notice.Length != 0)
            {
                panel.Children.Add(Explanation(notice));
            }

            if (!songsOnly)
            {
                if (leader.Length == 0)
                {
                    panel.Children.Add(Explanation(UiStrings.TakeLeadHint));
                }

                Add(leading ? UiStrings.ReleaseLead : UiStrings.TakeLead, ToggleLead);
                if (!leading)
                {
                    Add(following ? UiStrings.Unfollow : UiStrings.Follow, ToggleFollow, true);
                }
            }

            Add(publisher == null ? UiStrings.Leave : UiStrings.StopSharing, LeaveGroup, true);
            panel.Children.Add(actions);
        }

        return new Border
        {
            Background = Brush.Parse("#F1F7FA"),
            CornerRadius = new(12),
            Padding = new(10),
            Margin = new(0, 14, 0, 0),
            Child = panel
        };
    }

    internal static string NetworkHint(string? input, LanAddress[] networks)
    {
        if (networks.Length == 0)
        {
            return UiStrings.CheckThatWiFiOrEthernetIsConnected;
        }

        var local = string.Join("   ·   ", networks.Take(2).Select(lan => $"{lan.Adapter}  {lan.Address}"));
        if (IPEndPoint.TryParse(input?.Trim() ?? "", out var remote) && remote.AddressFamily == AddressFamily.InterNetwork &&
            !IPAddress.IsLoopback(remote.Address) && !networks.Any(lan => lan.Contains(remote.Address)))
        {
            return local + "\n" + string.Format(UiStrings.OutsideNetworkFormat, remote.Address);
        }

        return local;
    }

    internal Func<Discovery> CreateBrowser { get; init; } = Discovery.Create;

    private void JoinDialog()
    {
        var address = new TextBox { Watermark = UiStrings.AddressAndPortEG1921681851722 };
        var cancellation = new CancellationTokenSource();
        var networks = LanAddress.Current();
        var hint = Explanation(NetworkHint(null, networks));
        address.TextChanged += (_, _) => hint.Text = NetworkHint(address.Text, networks);
        var status = Explanation(UiStrings.LookingForNearbyPublishers);
        var found = new StackPanel { Spacing = 7 };
        var manual = new StackPanel { IsVisible = false, Spacing = 9 };
        var toggle = Btn(UiStrings.EnterAddress, null, light: true);
        toggle.Click += (_, _) =>
        {
            toggle.IsVisible = false;
            manual.IsVisible = true;
            address.Focus();
        };
        var nearby = new NearbyPublishers();
        Discovery? browser = null;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        bool closed = false, joining = false;

        void Render()
        {
            if (closed || joining)
            {
                return;
            }

            var current = nearby.Rooms.ToArray();
            status.Text = current.Length == 0 ? UiStrings.LookingForNearbyPublishers : UiStrings.SelectADeviceToJoinItsPlaylist;
            if (found.Children.Select(b => b.Tag).SequenceEqual(current))
            {
                return;
            }

            found.Children.Clear();
            foreach (var room in current)
            {
                var button = TaskButton(room.Device, () => Join(room.Host, room.Port, room.Fingerprint, room.Device), "sign-in");
                button.Tag = room;
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
                found.Children.Add(button);
            }
        }

        void Browse()
        {
            if (closed)
            {
                return;
            }

            var old = browser;
            browser = null;
            old?.Dispose();
            networks = LanAddress.Current();
            nearby.BeginSweep(networks);
            hint.Text = NetworkHint(address.Text, networks);
            Render();
            var next = browser = CreateBrowser();
            next.Found += room => Dispatcher.UIThread.Post(() =>
            {
                if (!closed && browser == next && nearby.Found(room))
                {
                    Render();
                }
            });
            next.Removed += name => Dispatcher.UIThread.Post(() =>
            {
                if (!closed && browser == next && nearby.Removed(name))
                {
                    Render();
                }
            });
            void Failed()
            {
                if (!closed && browser == next && !joining && found.Children.Count == 0)
                {
                    status.Text = UiStrings.RetryingDiscovery;
                }
            }

            next.Failed += _ => Dispatcher.UIThread.Post(Failed);
            try
            {
                next.Browse();
            }
            catch (Exception) { Failed(); }
        }

        async Task Join(string host, int port, string? fingerprint, string? device = null)
        {
            if (closed || joining)
            {
                return;
            }

            var client = new Peer(profile, SingleView ? approvals.TabletName() : null);
            client.Changed += () => Dispatcher.UIThread.Post(() => { if (peer == client) { RefreshLive(); } });
            try
            {
                joining = true;
                if (device != null)
                {
                    manual.IsVisible = false;
                    toggle.IsVisible = true;
                }

                toggle.IsEnabled = manual.IsEnabled = found.IsEnabled = false;
                var publisherName = device ?? UiStrings.ThePublisher;
                status.Text = string.Format(UiStrings.ConnectingToFormat, publisherName);
                var reply = await client.Join(host, port, fingerprint, cancellation.Token,
                    () => Dispatcher.UIThread.Post(() => { if (!closed && joining) { status.Text = string.Format(UiStrings.WaitingForApprovalFormat, publisherName); } }));
                if (closed)
                {
                    client.Dispose();
                    return;
                }

                if (reply.List == null)
                {
                    throw new InvalidDataException(reply.Error is { } reason ? Ui.GroupError(reason) : UiStrings.PlaylistUnavailable);
                }

                peer = client;
                songsOnly = client.SongsOnly;
                if (!songsOnly)
                {
                    named = null;
                    localProjecting = false;
                    following = true;
                }

                CloseDialog();
                Receive(reply);
                if (songsOnly)
                {
                    Draw();
                }

                if (client.OffersLocalSync)
                {
                    OfferLocalLibrary(client, device ?? host);
                }

                if (client.Invitation is { } access)
                {
                    OfferLibrary(access);
                }
            }
            catch (Exception ex)
            {
                client.Dispose();
                if (closed)
                {
                    return;
                }

                joining = false;
                toggle.IsEnabled = manual.IsEnabled = found.IsEnabled = true;
                Render();
                if (ex is SocketException or TimeoutException)
                {
                    var reason = ex is SocketException socket ? socket.SocketErrorCode.ToString() : UiStrings.TimedOut;
                    throw new IOException(string.Format(UiStrings.PublisherUnreachableFormat, $"{host}:{port}", reason), ex);
                }

                throw;
            }
        }

        manual.Children.AddRange([Text(UiStrings.PublisherAddress),address,hint,TaskButton(UiStrings.RequestToJoin,async ()=>
        {
            var input=address.Text?.Trim() ?? "";
            int split=input.LastIndexOf(':');
            if (split<1 || !int.TryParse(input[(split+1)..],out int port) || port is < 1 or > System.Net.IPEndPoint.MaxPort) { throw new ArgumentException(UiStrings.EnterTheAddressAndPortShownInSharing); } var pin=nearby.Rooms.FirstOrDefault(r=>$"{r.Host}:{r.Port}".Equals(input,StringComparison.OrdinalIgnoreCase))?.Fingerprint;
            await Join(input[..split],port,pin);
        })]);
        Dialog(UiStrings.JoinAPlaylist, new StackPanel { Spacing = 12, Children = { status, found, toggle, manual } }, () =>
        {
            closed = true;
            timer.Stop();
            cancellation.Cancel();
            cancellation.Dispose();
            browser?.Dispose();
        }, maxWidth: 480);
        timer.Tick += (_, _) => Browse();
        Browse();
        timer.Start();
    }

    private void OfferLocalLibrary(Peer client, string name)
    {
        string? id = client.PublisherId;
        var choice = approvals.Publishers.FirstOrDefault(p => p.Fingerprint == id && p.SongsOnly == songsOnly);
        if (!songsOnly && choice is { Sync: false })
        {
            return;
        }

        if (credentialProblem)
        {
            if (songsOnly)
            {
                LeaveGroup();
            }

            Message(UiStrings.ReconnectBeforeSync);
            return;
        }

        void Choose(bool sync, bool remember)
        {
            if (peer != client)
            {
                return;
            }

            try
            {
                if (remember && id != null)
                {
                    approvals.SetChoice(id, name, sync, songsOnly);
                }

                if (sync)
                {
                    localSync = new LocalSync(library, LocalEligible, songsOnly);
                }

                if (modal.IsVisible)
                {
                    CloseDialog();
                }

                if (!sync)
                {
                    return;
                }

                Draw();
                Poll();
            }
            catch (Exception ex) { Fail(ex); }
        }

        if (choice is { Sync: true })
        {
            Choose(true, false);
            return;
        }

        var save = new CheckBox { Content = UiStrings.RememberMyChoiceForThisPublisher, IsChecked = true, IsVisible = id != null };
        Dialog(UiStrings.SyncLocalLibraryPrompt, new StackPanel
        {
            Spacing = 14,
            Children =
        {
            Text(name,17,bold:true),
            Explanation(LocalInvite()),
            Explanation(UiStrings.ConflictResolutionNotice),
            save,
            Row(songsOnly ? Btn(UiStrings.Cancel,CloseDialog,light:true) : Btn(UiStrings.PlaylistOnly,()=>Choose(false,save.IsChecked==true),light:true),
                Btn(UiStrings.SyncLocalLibrary,()=>Choose(true,save.IsChecked==true)))
        }
        }, cleanup: () =>
        {
            if (peer == client && songsOnly && localSync == null)
            {
                StopGroup();
                Draw();
            }
        });
    }

    private void RememberedDevices()
    {
        var panel = new StackPanel { Spacing = 10 };
        if (approvals.Warning is { } warning)
        {
            panel.Children.Add(Explanation(warning));
        }

        panel.Children.Add(Text(UiStrings.WhenIPublish, 17, bold: true));
        panel.Children.Add(Explanation(UiStrings.ForgetDeviceHint));
        var allowed = approvals.All;
        if (allowed.Length == 0)
        {
            panel.Children.Add(Explanation(UiStrings.NoApprovedDevicesYet));
        }

        foreach (var group in allowed.GroupBy(d => d.Fingerprint))
        {
            var device = group.First();
            var details = new StackPanel { Spacing = 3, Children = { Text(Ui.Device(device.Device), 15, bold: true) } };
            foreach (var item in group)
            {
                details.Children.Add(Explanation(Ui.Access(item.Access) + (item.Container == null ? "" : "\n" + item.Container)));
            }

            var forget = Btn(UiStrings.Forget, () =>
            {
                try
                {
                    approvals.Forget(device.Fingerprint);
                    RememberedDevices();
                }
                catch (Exception ex) { Fail(ex); }
            }, UiStrings.Forget + " " + Ui.Device(device.Device), light: true);
            panel.Children.Add(Layout("Auto", "*,10,Auto", (details, 0, 0), (forget, 0, 2)));
        }

        panel.Children.Add(Text(UiStrings.WhenIJoin, 17, bold: true));
        panel.Children.Add(Explanation(UiStrings.JoinSettingsHint));
        var publishers = approvals.Publishers;
        if (publishers.Length == 0)
        {
            panel.Children.Add(Explanation(UiStrings.NoSavedLibraryChoicesYet));
        }

        foreach (var saved in publishers)
        {
            string[] choices = saved.SongsOnly ? [UiStrings.AskNextTime, UiStrings.SyncSongs] : [UiStrings.AskNextTime, UiStrings.PlaylistOnly, UiStrings.SyncLocalLibrary];
            var select = Choice(UiStrings.LocalLibrary + " • " + saved.Name, choices, saved.Sync ? choices.Length - 1 : 1, index =>
            {
                try
                {
                    approvals.SetChoice(saved.Fingerprint, saved.Name, index == 0 ? null : index == choices.Length - 1, saved.SongsOnly);
                }
                catch (Exception ex) { Fail(ex); }
            });
            var name = saved.SongsOnly ? saved.Name + " • " + UiStrings.LibraryOnly : saved.Name;
            panel.Children.Add(Layout("Auto", "*,10,Auto", (Text(name, 15, bold: true), 0, 0), (select, 0, 2)));
        }

        Dialog(UiStrings.RememberedDevices, panel, back: Settings, maxWidth: 590);
    }

    private void OfferLibrary(LibraryAccess access)
    {
        if (keys != null && keys.Primary.Container != access.Container)
        {
            Message(UiStrings.JoinedKeepLibrary);
            return;
        }

        if (keys?.Editor != null && !access.Editor)
        {
            return;
        }

        if (access.Matches(keys?.Primary))
        {
            return;
        }

        var rights = access.Editor ? UiStrings.EditorReadAndUpdateSharedSongs : UiStrings.MusicianDownloadSharedSongs;
        Dialog(UiStrings.JoinSharedLibraryPrompt, new StackPanel
        {
            Spacing = 14,
            Children =
        {
            Text(access.Container,16,bold:true), Text(rights,15),
            Explanation(UiStrings.KeepLibraryAccessPrompt),
            Row(Btn(UiStrings.PlaylistOnly,CloseDialog,light:true),Btn(UiStrings.ConnectAndSync,()=>
            {
                LibraryKeys updated;
                try { updated=new LibraryKeys(access,keys?.Reader); }
                catch (InvalidDataException ex) { Fail(ex); return; }
                if (!Install(updated,cloud?.EditorName ?? "")) { return; } CloseDialog();
                _ = SyncNow();
            }))
        }
        });
    }
}
