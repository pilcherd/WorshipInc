# Worship Inc Next

![Worship Inc — Play together. Stay in sync. Chord charts, setlists and live lyrics on iPad.](Marketing/GitHub-Banner.png)

Worship Inc Next is an Avalonia song library, playlist and presentation app for worship teams. This repository contains the new app, its tests and its packaging tools. It builds independently of the original Windows client and Central website.

## Windows installers

Open [Releases](https://github.com/pilcherd/WorshipInc/releases) and choose **x64** for Intel or AMD, or **arm64** for Windows on Arm. Install either the EXE or the MSI. On Arm, try the MSI if the EXE fails when requesting administrator access. All release installers are signed, include the .NET 10 runtime and add a Start menu shortcut. Development builds from [Build and test](https://github.com/pilcherd/WorshipInc/actions/workflows/build.yml) are unsigned.

[Build and signing instructions](Packaging/README.md) cover both Windows installers and the manual [iPad App Store Connect workflow](https://github.com/pilcherd/WorshipInc/actions/workflows/ipad-store.yml).

## Run locally

Run `dotnet run --project Desktop` with the .NET 10 SDK. To build a standalone Windows folder, use the publish commands below.

For a second profile on this PC, run the following command from the project folder.

```powershell
.\Desktop\bin\WindowsArm64\WorshipInc.exe --guest
```

![Sample playlist with chords](Preview.png)

The main Windows profile looks for `%LOCALAPPDATA%\WorshipInc\Database\SongDatabase.sdf` and `PlaylistCache2.wipl` when no new playlist exists. The helper reads a temporary copy of the database in read-only mode. It converts active songs, preserves playlist order, key and selected song, and skips old capos. It uses the old Verdana measurements for version 1 charts. A title with no music becomes an editable empty chart. An interrupted import can be retried. A saved empty playlist stays empty.

The new app stores its own files under the platform's local application data directory in `WorshipInc.Next`. Each song has a UTF-8 `Songs/<id>.cho` file. The playlist, current selection, section, transpositions and chord visibility live in `playlist.json`. Back up the whole folder while the app is closed. Backgrounds are local copies. The guest profile has a separate subfolder, skips migration and starts with sample songs. Devices without old data also get sample songs.

## Interface language

Open **Settings → Language** to choose English, Spanish, French, Brazilian Portuguese, German, Indonesian, Filipino, Swahili, Italian, Dutch or Polish. Choose **Device language** to follow the operating system. Unsupported languages and missing labels fall back to English.

Each profile remembers its own choice. Switching languages leaves song titles, lyrics, chords, section names, projected words and shared playlists unchanged.

The English labels in [UiStrings.resx](Client/Languages/UiStrings.resx) generate strongly typed properties such as `UiStrings.AddSong` at build time. Use these properties when creating or refreshing controls so language changes take effect immediately. English is the fallback.

Translate the interface in [Client/Languages](Client/Languages) and validation messages in [Core/Languages](Core/Languages) using the same keys and numbered placeholders such as `{0}` and `{1}`. For a new locale, add `UiStrings.<code>.resx` and `Messages.<code>.resx`, register its code and native name in `Client/Ui.cs` and add the code to `CFBundleLocalizations` in `iPad/Info.plist`.

## Play and edit

- On Windows and iPad, enable **Keep screen awake** in the **Display** section of **Settings**. It defaults to off and is remembered locally for each profile. While the operator window is active, Windows uses the same display and system requests as PowerToys Awake. PowerToys does not need to be installed. On iPad, the active operator scene temporarily disables the idle timer. Switching apps, minimizing or closing Worship Inc restores normal idle behavior. You can still lock the device or put it to sleep manually.
- Use the **+** at the top of the playlist to search, create or edit songs. **Open file** accepts ChordPro and Worship Inc version 2 XML.
- Swipe one finger left across the lyrics for the next song or right for the previous song. Each swipe moves one song, including in full screen. Swiping works whether or not you control projection.
- Local search lists title matches first, then songs containing the words in their lyrics, then author matches. An excerpt shows where the words occur. Chords and line breaks don't interrupt a phrase.
- Search results scroll continuously. Double-click a song row or select **Add** to append it. The library stays open and the search box clears and regains focus. Close the dialog when you're finished.
- Copy plain lyrics, a chord sheet or ChordPro, then click the clipboard **+** between **Playlists** and **Settings** or choose **Paste song** in the library. The draft keeps a written key. If it's missing, the app suggests a major or minor key from the chords. Check the **Key** field before saving, especially for ambiguous progressions. Lyrics alone leave the key blank. Instrumental chords sit side by side above an empty lyric line.
- **Save** stores a new song. **Save and add to playlist** also selects it when working alone. **Cancel edit** discards the draft.
- Use **−** to remove the selected occurrence, **↑** and **↓** to reorder, and the trash icon to clear after confirmation. These controls leave the library intact.
- Use **♭** and **♯** to change the concert key by a semitone for every appearance of the song in the playlist. The current leader controls this key. Capo is personal for each song and resets on exit. In A with capo 2, play G shapes. An A/C# chord appears as G/B.
- The editor key describes the written chords. Use the **Minor keys** submenu for minor songs. Transposition uses the destination major or minor scale to spell roots and bass notes, keeps extensions and alterations intact and always starts from the original chart. When a chromatic note would require a double accidental, the chart uses a simpler equivalent spelling.
- The **Key** column shows each song’s concert key. A dash means no key is set. Capo changes only affect your own chord shapes.
- Use **Edit → Sequence** to choose the order for a song. The projector controller can also use the pencil atop the verse panel. Tap sections in performance order, including any repeats. Move or remove individual steps and save. **Clear** returns to the written order. The sequence is saved in a ChordPro comment and travels with the song. The chart still shows each written section once.
- **Settings → Song sheet → Show sequence panel for all songs** hides or shows both the panel and its editing controls on this device. It starts enabled. Hiding it keeps the saved orders.
- The whole chart fits above the bottom controls. Read down each column, then across. Columns adjust their widths to fit the lyrics and chord groups. Thin rules separate sections and columns, and the selected section has a mint background. **Settings → Song sheet → Maximum song text size** sets the upper limit. For more space, hide chords or go full screen.
- **Page Up** raises the playlist key one semitone and **Page Down** lowers it. Hold **Ctrl** (or **Command** on Mac) to move your own capo up or down one fret. These shortcuts work on the song sheet, including full screen.
- Left and Right change songs. Select the four outward arrows or press F11 to hide the playlist. Use Previous and Next in full screen. On desktop, **Escape** restores the playlist and the previous window size. If a dialog is open, Escape closes it first.
- Choose **Control projector** beside **Chords**, then **Enable verse selection** to project one verse at a time. Tap a section, use the right-hand buttons or press Up and Down to step through the sequence. Choose **Project whole song** to return to full lyrics. **Chords** changes only your own chart.
- End a lyric line with `*` to join it to the next lyric line in the same section. For example, `Morning light*` followed by `across the water` displays as “Morning light across the water”. The editor keeps the original rows and markers. The musician's chart keeps the chords and can wrap for space.
- Open **Settings → Song sheet** using the gear icon to adjust text size or choose a PNG or JPEG as a general background or song override. **Use general** removes only that song's override. **Restore sea** removes the general override. Full screen keeps the song sheet white.

### Saved playlists

Select the **Playlists** icon beside the settings gear at the top of the sidebar. The most recently saved lists appear first. Enter a name and choose **Save**. To update the same list, leave its name in place. Typing a different name creates a copy.

- Tick **Private** beside the name and save to keep a playlist on this device. Private playlists stay out of local sync, Azure and live sharing. Each song keeps its own sharing setting. A playlist containing private songs is always private.
- To change privacy, open the local playlist, change **Private** and save. Other devices keep any copies they already have. For an Azure playlist or a live group playlist, enter a new name to save a private copy without changing the shared version.
- **Open** restores the order, repeated songs, key changes and selected song and section. The app uses the latest charts in your library. Capo remains personal and temporary. Only the leader can open a different list for a live group.
- The trash icon asks before deleting a saved list. It leaves your songs and working playlist intact. Clearing the working playlist starts a new one and keeps the saved versions.
- The app restores your working list on restart from `playlist.json`. Only explicit saves update the named versions in `playlists.json`. If another device has changed a saved list, open its latest version or save your arrangement under a different name.
- **Playlist + local library** syncs named playlists and deletions between participating devices. Lists containing private songs stay local. Azure-managed playlists and lists using Azure songs are excluded from this exchange. **Playlist only** shares just the live list.
- With Azure editor access, select **Share** next to a saved playlist and confirm sharing its songs. Edits and deletions then sync through the shared library. Read-only members can open a shared playlist and save a personal copy under a different name. Syncing saved playlists never switches the live selection. A conflicting Azure arrangement is kept as a local recovered copy.

### External display

On the Windows PC, Mac or iPad connected to the projector, open **Settings → External display**. Changes appear in the preview first. **Save settings** applies them to the live screen. **Cancel** discards them.

On **macOS**, use System Settings → Displays to extend your desktop. Keep Worship Inc on the operator screen and select the other screen for the audience. The borderless projector fills the display, including the menu bar and Dock area.

On **iPad**, connect a display by cable or AirPlay and keep the app in the foreground. Select **Output & CCLI → Automatic** to use the external presentation screen whenever iPadOS provides one. If you see a mirror or an extended desktop, check the display mode and check what the audience sees when projection stops. **None** releases the screen to iPadOS, which may resume mirroring.

- **Size & layout** opens first. Clear **Auto font size** to choose a lyric size. Manual sizes scale with the screen height relative to 1080 pixels and shrink when a long section needs more space. Adjust the credit size, horizontal and vertical alignment, line spacing and four margins separately.
- **Appearance** sets the typeface, weight, text colour, outline and shadow. You can hide credits without removing your number.
- **Background** offers a solid colour, the local song sheet background or a separate PNG or JPEG. Set image fit and darkening here. Choose a standby logo to enable the picture button beside **Chords** while projecting. Press the music note to resume the lyrics.
- **Output & CCLI** lets you select **None**, **Automatic** (the first other screen) or a specific monitor. New profiles default to **None**. Enter the CCLI licence number once to show a small credit at the lower left on each slide with the title, author and any copyright notice. Leave the number blank to hide the whole credit. In the editor, **Author** and **Copyright** map to the ChordPro fields of the same name. Older songs can still use their composer, lyricist or artist for the author.

Select **Custom style for this song** before editing to override the defaults for that song. Clear it and save to return to the defaults. The monitor, licence number and standby logo apply across songs. These settings stay in this profile in `external-display.json`. Projection images are stored in the local `Projection` folder.

1. On each projecting device, choose **Automatic** or a specific screen and **Save settings**. The screen stays available to other apps until someone takes projector control. Choose **None** to turn off that local output. Devices set to **None** can still control the group's screens.
2. Join the same playlist using the updated app. On the device calling the cues, select the projector icon in the song toolbar. The icon turns teal. Anyone can take over with the same icon. Taking control leaves playlist leadership unchanged.
3. Each time you take control, projection immediately shows the current public song in **Whole song** mode. The page icon switches between **Enable verse selection** and **Project whole song**. Only the projector controller can switch modes. Releasing or losing control removes the verse buttons and highlight from your sheet. Leading or following a playlist never enables verse selection on its own.
4. Under **External display → Output & CCLI → Lines per slide**, choose **Whole verse** or 1–5 lines. In verse selection mode, tap a group or use the up and down arrows. Each section starts a new group. On the external display, short lines within the selected group can share a row when that allows larger text. The control screen keeps the original line breaks and the saved song stays unchanged.
5. Enable **Keep the same verse font size throughout each song** under **Output & CCLI** to fit all the song’s verses, choruses and bridges at one size. The longest or tallest slide sets the limit. Each new song is measured separately. Whole-song mode is independent.
6. With **Follow** on, the projector controller follows the leader’s song. In verse mode the screen stays black through any number of song changes, including playlist clicks, swipes and Previous or Next. Select a verse to put lyrics on screen. The leader’s verse changes leave that selection alone. In whole-song mode the entire song appears automatically. Turn Follow off for independent projection.

Press the active projector icon again to release control. Releasing control, losing the controller or leaving the group closes the projection window. The desktop may become visible. The selected screen is remembered. The same take-control and selection steps work when playing alone. Private songs never appear on an external display.

The library and song editor show **plays** and **last played**. A song counts once after its lyrics have stayed on the external display for **more than 60 seconds**. Switching sections or switching between a section and the whole song keeps the timer running. A blank screen, logo, different song or closed output ends the run. Browsing or previewing alone never counts. Each projecting profile stores its own totals and local dates in `play-history.json`, even when another musician sends the cues. History stays off the shared library.

### Visual song editor

Choose **Edit** on the song sheet or in the library. The editor uses the whole window. Follow each column from top to bottom. The next column fills as you add more lines. Save and Cancel stay in view.

- Type directly in a lyric field. Press Enter to split the line or Backspace on an empty line to remove it. **+ Line** adds a line at the end of that section.
- Drag a yellow chord label horizontally and release over the desired syllable. Tap above the words to add a chord, then type its name in the bottom bar.
- Tap an existing label to rename it, move it one character with the arrows, or remove it. **Done** closes the chord controls.
- Choose **+ Section** to append a section. Type a custom heading or use the dropdown to change the section type.
- **Undo** and **Redo** work on the current draft. **ChordPro** switches to the underlying text. **Visual editor** switches back. Only **Save** or **Save and add to playlist** writes the song to your library.

![Visual song editor with a sample chart](Editor.png)

### Example ChordPro chart

```text
{title: Morning Light}
{key: A}
{start_of_verse: Verse 1}
[A]Morning light across the [D]water
{end_of_verse}

{start_of_chorus: Chorus}
[D]We lift our [A]voices
{end_of_chorus}
```

The renderer supports common title, artist, key, section, comment, repeat-chorus and inline chord notation. Advanced ChordPro layout, diagrams and tablature formatting are outside this build.

## Sync a library on the local network

1. Before sharing, choose **+ → Edit** on any personal chart that must stay on this device. Tick **Private** and save. You can also tick **Private** when writing a new song. Existing songs and imports start with this option off.
2. To keep an independent arrangement, choose **Private copy** in the song list, enter a different title and select **Create private copy**. Edit the new chart without changing the original. For an Azure song use **History & options → Make private copy**. Use **Private only** in the library to find these songs.
3. On a trusted LAN, choose **Settings → Publishing → Playlist + local library** once, then click **Publish**. Each participant opens **Join** and selects the publisher to send a request. After approval, the participant chooses **Sync local library** to exchange their library or **Playlist only** to follow without exchanging songs. Use this version of the app on all participating devices.
4. Click the group status in the sidebar to see **Local library** and the synced song count. The **+** button opens the library for everyone. Anyone who opts in can add and edit songs in the synced library. **Leave** and **Stop sharing** end sync. Downloaded songs remain on each device.

No internet, Azure account or central service is required. Sync is two-way and includes non-private local songs from every participant, including previous imports and songs outside the playlist. Songs are matched by ID. A local record of the last synced contents lets the app exchange offline edits when you reconnect. If two changes compete, the publisher keeps the first accepted revision and the other device saves its own draft under a new private title. The connection uses TLS. Approved members can keep a copy.

**Private** excludes a chart from library sync, Azure upload, shared playlists and projection. A mixed playlist is published without its private entries and the publisher's original playlist returns on stopping. Change an existing song's privacy outside a group session. Marking a previously distributed song private cannot remove copies on other devices. Privacy controls sharing within Worship Inc. The local ChordPro file is still readable to anyone with access to the profile.

Azure-managed songs use their own sync and permissions. They can appear in a live playlist but do not enter the local library exchange. No Azure credentials travel in a local library session.

## Shared library with Azure Blob Storage

One organiser sets up a private Azure container for the group. Each app connects directly to Azure. The group can keep using downloaded songs at home or offline. Open **Settings → Azure SAS settings** to connect or replace credentials, including in full screen. Once connected, open **Settings → Manage library** to sync, share songs or disconnect.

### Set up once

1. In the Azure portal, choose a dedicated standard general-purpose v2 storage account. Hot storage with local redundancy is a starting point. Leave hierarchical namespace off. Enable [blob versioning](https://learn.microsoft.com/en-us/azure/storage/blobs/versioning-overview) under **Data protection** for history and restore. Consider 30 days of soft delete and a retention policy for older versions.
2. Under **Data storage → Containers**, create a private container for this group alone. A container credential covers every file in it. Keep unrelated data out of the container.
3. Generate a full HTTPS-only **container SAS URL** with an expiry. An editor needs **Read, List, Write**. **Create** is also accepted. Omit delete and other permissions. For a download-only group, use **Read, List**. To offer both roles, generate a separate URL for each. Never enter a storage account key or connection string.
4. For easier revocation, use a [stored access policy](https://learn.microsoft.com/en-us/rest/api/storageservices/define-stored-access-policy) per role and a container service SAS tied to that policy. This option requires an account that permits Shared Key authorization. Check the permissions in Azure before confirming them in the app. A policy URL can omit the permissions, so the app cannot independently verify its role.
5. Open **Settings → Azure SAS settings**, paste the full URL into the matching field, and optionally enter a name for history. **Test access** checks listing only, without a test upload. **Connect and sync** saves the credentials and downloads the shared charts. Supported addresses look like `https://account.blob.core.windows.net/container?…`. Each profile connects to one container.

### Share and edit songs

- Personal songs, including first-run imports, stay out of Azure until you select **Settings → Manage library → Share songs**. Use **Share** on one row or search and choose **Share matching songs**. This includes matches outside the visible rows and excludes songs marked **Private**.
- Shared charts are UTF-8 ChordPro files named `songs/<guid>.cho`. Blob metadata records title, artist, original key, optional editor name and archive state. The name is self-reported. Shared playlists use `playlists/<guid>.json` with references to shared charts and the saved key changes. Deleting a playlist writes a deletion marker using existing write access. The working playlist, capo and backgrounds stay local.
- **Save shared** queues the edit locally. Sync runs after edits, on opening the app and about every five minutes while the main screen is open. Use **Sync now** to check immediately. Incoming library revisions are held out of a live playlist until the session ends.
- Each save [checks the file revision](https://learn.microsoft.com/en-us/azure/storage/blobs/concurrency-manage). If two members edit the same song, choose **Review changes**. **Keep both** saves your draft as a personal song and uses the shared revision. **Use shared** discards your draft. **Replace shared** attempts to publish your draft against the revision you reviewed.
- **History & options** offers a private copy, version previews and, for editors, restore and archive. Restoring creates a new revision. Archiving hides a song without deleting the blob. Use **Archived songs** to bring it back.

### Invite musicians

Choose **Settings → Publishing** and select musician or editor access before clicking **Publish**. Library roles appear only when you have their respective URLs. Each person opens **Join** and selects the publisher to send a request. Check the device and access level before approving. Joining with library access transfers the selected credential over TLS. Only accepting the invitation saves it. The credential stays usable after leaving the playlist.

Treat the SAS URL as a password. Anyone with a valid SAS can pass it on. **Stop sharing** ends new invitations. **Disconnect** removes the credential from this profile and keeps downloaded charts as personal copies. Neither action revokes other devices. To withdraw access, revoke the stored policy or let the SAS expire, then distribute a replacement to remaining members. **Replace credentials** replaces the complete set of URLs. Revocation cannot erase downloaded copies. Shared tokens provide group access without individual member accounts.

The app uses Windows user-scoped DPAPI or Apple Keychain for local credentials. The sync index in `shared-library.json` stores links, revision identifiers and pending work. Keep it with the Songs folder. After moving to another device, reconnect to the same container.

## Play together

**Settings → Publishing** saves a choice for the next time you publish. Changing it during a session leaves that session unchanged.

- **Playlist only** is the default. Share the current live playlist and projector controls.
- **Library only** exchanges eligible local songs in both directions. Each device keeps its own live playlist, saved playlists and projector controls. Update both devices to use this mode.
- **Playlist + local library** shares the live playlist and projector controls and offers two-way sync of eligible songs and saved playlists.
- Azure musician and editor options share the live playlist and invite approved members to the selected container.

1. On a trusted private network, click **Publish** to start immediately. Allow private-network access if prompted. Keep this device running and active.
2. On another device, open **Join**. Click a computer name once to send the request immediately. The playlist opens automatically when the publisher approves. The list updates automatically, hides this device and shows each nearby publisher once. For manual connections, select **Enter address**, enter the address and port from **Sharing** on the publisher, then click **Request to join**. Use `127.0.0.1` and the published port for a second local window. New requests expire after one minute. **Deny** or Escape declines.
3. The publisher starts as leader. Anyone can turn **Lead** on to take over or off to step down while staying connected. Taking the lead turns **Follow** off for the new leader and on for the previous leader. Other musicians keep their own settings. Joining turns **Follow** on. Browsing while following lasts until the next leader selection. Turn **Follow** off to browse independently. The group box shows the leader’s current song title while you browse. Turn **Follow** back on to return to the leader. Projector control is independent. Use Ctrl+L for Lead, Ctrl+F for Follow and Ctrl+P for projector control.
4. Everyone can add, remove, reorder and clear playlist entries. Removing the live song keeps it on screen until the leader selects another song. Update the publisher and participants to enable shared editing. Only the leader can change the key or open a replacement playlist.
5. **Leave** restores a guest's own playlist. **Stop sharing** ends the session. New songs added to a shared playlist are saved by the publisher. Guest navigation and capo settings do not replace the publisher's local preferences.

**Settings → Remembered devices** manages two independent choices. Both default to remembering your answer. Clear the checkbox on either prompt for a one-time decision.

- **When I publish** shows devices allowed to rejoin automatically. Approval is specific to the guest app profile, access level and, for Azure, the container. A different device with the same name needs separate approval. **Forget** removes that device's approvals for future joins. It leaves current connections and previously shared credentials intact.
- **When I join** saves **Sync local library** or **Playlist only** per publisher. Sync automatically exchanges eligible songs and saved playlists on subsequent joins with that publisher when local sync is offered. Choose **Ask next time** to see the prompt again. Closing the prompt without selecting a choice leaves the session in playlist-only mode.

Approvals and library choices stay in the local app profile. Both devices need this build to remember one another across restarts and address changes. The first connection after updating needs approval.

Use the updated build on the publisher, controller and receiving devices for immediate cue delivery. The publisher notifies connected devices when the leader or projector selection changes. A verse change moves the highlight in place and keeps the playlist scroll position. Browsing independently still lets the projector follow its controller. Older builds fall back to periodic checks.

Native DNS-SD advertises `_worshipinc._tcp` with a public certificate fingerprint. All sessions use TLS. Discovery and manual addresses rely on a trusted local network. Device names are self-reported. Check who is requesting access before approving and do not forward the port. All devices need the updated client.

After sleep or a change of network, Worship Inc renews its Bonjour announcement automatically. The publisher keeps the same playlist and port. **Reconnecting…** means the announcement is being renewed. **Waiting for LAN…** means Windows is waiting for a usable network address. If registration fails, **Retrying Bonjour…** appears and Worship Inc retries automatically. Guests whose connection timed out during sleep can leave **Join** open and select the publisher when it reappears.

If a publisher is missing, compare the Wi-Fi or Ethernet addresses in **Sharing** and **Join**. Windows prefers the local network adapter when a VPN is also connected. A VPN can stay connected if it allows traffic to that network. If discovery fails, enter the current address and port directly. If connecting times out, check that devices can communicate on the Wi-Fi network and that the publisher's firewall allows the exact copy of Worship Inc running on the trusted network. **Waiting for the publisher to approve** means the encrypted connection succeeded and the request was sent.

### Windows Firewall

On startup the Windows app checks the active firewall profile for local publishing. **Settings → Windows Firewall** repeats this check, including after moving the app or changing networks. Joining another publisher does not require an inbound rule.

If a rule is missing, choose **Allow local publishing** on a trusted network and approve the Windows administrator prompt. The rule permits inbound TCP for this executable from the displayed subnet on the current firewall profile. The same rule applies on other networks that use that profile and subnet. Sharing still requires approval for each guest. **Not now** leaves the firewall unchanged.

If Windows blocks the app or disallows local firewall rules, review the existing rule or contact the network administrator. The app leaves those policies in place. To remove an exception later, look for **Worship Inc - local publishing** in Windows Defender Firewall with Advanced Security under **Inbound Rules**.

## Build and verification

The UI includes regular-weight vector paths from [Phosphor Icons](https://github.com/phosphor-icons/core) 2.1.1 under the [MIT license](Client/Phosphor-LICENSE.txt). They are bundled in `Client/Phosphor.axaml` and work offline.

Use the .NET 10 runtime with a compatible SDK. On Windows the migration helper also targets .NET Framework 4.8 x64 and uses the Microsoft SQL Server Compact NuGet package. Its native files and licence are packaged in the Windows output only.

```powershell
dotnet build WorshipInc.Next.slnx -c Release
dotnet run --project Desktop
dotnet run --project Tests -c Release
dotnet run --project Tests -c Release -- --legacy --discovery
dotnet run --project Tests -c Release -- --projector
dotnet publish Desktop -c Release -p:PublishProfile=WindowsArm64
dotnet publish Desktop -c Release -p:PublishProfile=WindowsX64
```

Publish on Windows to include the optional legacy importer. These commands update the two self-contained folders. To refresh the ZIPs after publishing, run the following commands.

```powershell
Compress-Archive -Path Desktop/bin/WindowsArm64 -DestinationPath Desktop/bin/WorshipInc-WindowsArm64.zip -Force
Compress-Archive -Path Desktop/bin/WindowsX64 -DestinationPath Desktop/bin/WorshipInc-WindowsX64.zip -Force
```

Normal tests use demo charts, simulated Azure responses, loopback TCP and TLS, and Avalonia headless rendering. The optional Windows checks use a temporary copy of the local library and a short-lived native discovery advertisement. The separate `--projector` check requires an extended display and measures a transparent full-screen window without opening the song library. No cloud account is needed for tests.

For macOS, run `dotnet run --project Desktop` on a Mac with the .NET 10 SDK. These development builds are unsigned and have not been notarized.

### iPad

The separate `iPad/iPad.csproj` targets .NET 10 and iPadOS 15 or later. Use a Mac with Xcode, a matching .NET iOS workload and an iPad simulator runtime. The desktop solution deliberately excludes Apple workloads.

1. From the project root, run `dotnet workload restore iPad/iPad.csproj`.
2. Boot one fresh iPad in Simulator. Run `sh iPad/check-simulator.sh` to build the Release app, install it, start it and verify first-run playlist creation. The script leaves the app open and refuses to overwrite an existing installation.
3. Check that the first song appears. Rotate the simulator, open the pencil, set a repeated chorus under **Sequence**, save, and relaunch to check persistence.
4. For hardware testing, configure Apple development signing and build for `ios-arm64`. Allow local network access on a trusted Wi-Fi network. Confirm discovery and join approval in both directions, touch dragging of chords, file import, and Keychain persistence with test credentials. Keep the app in the foreground while sharing.
5. With an external screen connected, check the idle desktop, verse and whole-song projection, and a disconnect and reconnect while a song is selected. Take control from another device, confirm that the iPad output follows it, then release control and check that the presentation window closes.

The headless checks in `Tests/TabletChecks.cs` use the single-view startup path and disposable local data. They run without Apple tools. A Windows build can compile the iOS assemblies with the workload installed. Use the Mac check to verify native linking and startup.

Windows was tested locally, including full-screen bounds on a secondary display with different scaling. Mac and iPad execution, real Azure access, visible projector output and joining between separate devices still need hardware or service verification.
