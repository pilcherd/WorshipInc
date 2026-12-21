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
        var book=library.Playlists;
        if (book.Warning!=null) { Message(book.Warning); return; }
        var current=book.Active(named);
        var name=new TextBox { Watermark="Playlist name",MaxLength=100,Text=current?.List.Name ?? "" };
        AutomationProperties.SetName(name,"Playlist name");
        var privacy=new CheckBox { Content="Private",IsChecked=current?.LocalOnly==true };
        AutomationProperties.SetName(privacy,"Private playlist");
        HoverHint.SetTip(privacy,"Keep this playlist on this device. Song sharing stays unchanged.");
        var rows=new StackPanel { Spacing=2 };
        var save=Btn("Save",SaveCurrent,"Save playlist",icon:"floppy-disk");
        var hint=Explanation("");
        bool CanWrite(StoredPlaylist record) => record.Container==null ||
            cloud is { CanWrite:true } && record.Container==cloud.Container;
        bool SameName()=>current!=null && current.List.Name.Equals(name.Text?.Trim(),StringComparison.OrdinalIgnoreCase);
        void RefreshSave()
        {
            bool update=SameName();
            bool privateSongs=list.Items.Any(e=>e.Song.IsPrivate || library.Songs.GetValueOrDefault(e.Song.Id)?.IsPrivate==true);
            privacy.IsEnabled=!privateSongs;
            if (privateSongs) privacy.IsChecked=true;
            bool local=privacy.IsChecked==true;
            bool needsCopy=local && update && (current!.Container!=null || Online);
            save.Content=Caption("floppy-disk",update || current==null ? "Save" : "Save as new");
            bool readOnly=update && !CanWrite(current!);
            bool stale=update && book.Active(named)?.List.Reference!=named;
            bool missing=list.Items.Any(e=>!library.Songs.ContainsKey(e.Song.Id));
            save.IsEnabled=list.Items.Length>0 && !string.IsNullOrWhiteSpace(name.Text) && !readOnly && !stale && !missing && !needsCopy;
            hint.Text=list.Items.Length==0 ? "Add songs to the current playlist or open a saved one below." :
                missing ? "Sync the songs to your library before saving this playlist." :
                needsCopy ? "Enter a different name to save a private copy. The shared playlist will stay available." :
                stale ? "This playlist changed on another device. Open the latest version or enter a new name." :
                readOnly ? "Read-only playlist. Enter a different name to save your own copy." :
                local && Online ? "Saves a private copy on this device. The live group playlist stays shared." :
                privateSongs ? "Playlists containing private songs always stay on this device." :
                local && update && !current!.LocalOnly ? "Future changes stay on this device. Other devices keep any copies they already have." :
                local ? "Only on this device. This playlist cannot be synced or published. Song sharing stays unchanged." :
                current?.LocalOnly==true ? "This playlist will be available to publish and sync with a local group." :
                update ? "Save changes to this playlist, or enter a different name to save a copy." :
                $"{SongCount(list.Items.Length)} • Saves the order, keys and selected section.";
        }
        void SaveCurrent()
        {
            void Commit()
            {
                try
                {
                    bool local=privacy.IsChecked==true;
                    var doc=!local && SameName() && current?.Container!=null
                        ? cloud!.UpdatePlaylist(named!,list)
                        : book.Save(name.Text ?? "",list,SameName() ? named : null,isPrivate:local);
                    // A private snapshot of a live session must never become the group's working list.
                    if (!Online || !local) named=doc.Reference;
                    FinishPlaylistChange();
                }
                catch (Exception ex) { Fail(ex); }
            }
            if (privacy.IsChecked!=true && SameName() && current?.Container!=null && list.Items.Any(i=>cloud?.Find(i.Song.Id)==null))
                ConfirmPlaylist("Share added songs?","Saving this shared playlist also shares the new songs with everyone in the Azure library.",
                    "Share and save",Commit);
            else Commit();
        }

        void Refresh()
        {
            RefreshSave();
            rows.Children.Clear();
            foreach (var entry in book.Recent)
            {
                var doc=entry.List;
                bool selected=doc.Id==named?.Id;
                bool cloudList=entry.Container!=null;
                bool personal=entry.LocalOnly || doc.Items.Any(i=>library.Songs.GetValueOrDefault(i.Song)?.IsPrivate==true);
                var scope=cloudList ? entry.Pending ? "Azure pending" : "Azure" : personal ? "Private" : "Local";
                var heading=Text(doc.Name,16,selected ? "#08786E" : "#192C41",true);
                HoverHint.SetTip(heading,doc.Name);
                var details=Text($"{SongCount(doc.Items.Length)}   •   {doc.Modified.ToLocalTime():d MMM yyyy, HH:mm}   •   {scope}",13,"#536C84");
                var preview=Text(string.Join("   /   ",doc.Items.Take(8).Select(i=>library.Songs.GetValueOrDefault(i.Song)?.Chart.Title ?? "Missing song"))+
                    (doc.Items.Length>8 ? " …" : ""),13,"#536C84");
                var description=new StackPanel { Spacing=3,Margin=new(0,0,12,0),Children={heading,details,preview} };
                var actions=Row();
                if (!cloudList && !personal && cloud?.CanWrite==true && localSync==null)
                    actions.Children.Add(Btn("Share",()=>SharePlaylist(doc),"Share playlist "+doc.Name,light:true,icon:"cloud"));
                var open=Btn("Open",()=>OpenPlaylist(doc),"Open playlist "+doc.Name,light:!selected,enabled:CanEdit && !(Online && personal));
                if (Online && personal) HoverHint.SetTip(open,"Leave the group to open a private playlist.");
                actions.Children.Add(open);
                if (CanWrite(entry)) actions.Children.Add(Icon("trash","Delete playlist "+doc.Name,()=>DeletePlaylist(entry)));
                rows.Children.Add(new Border
                {
                    Background=selected ? Brush.Parse("#E6F7F3") : Brushes.Transparent,
                    CornerRadius=new(8),Padding=new(12,10),
                    Child=Layout("Auto","*,Auto",(description,0,0),(actions,0,1))
                });
            }
            if (rows.Children.Count==0) rows.Children.Add(Explanation("No saved playlists yet."));
        }

        var top=new StackPanel { Spacing=9,Margin=new(0,0,0,8),Children=
        {
            Text("Current playlist",15,bold:true),Layout("Auto","*,12,Auto,12,Auto",(name,0,0),(privacy,0,2),(save,0,4)),hint,
            new Border { Height=1,Background=Brush.Parse("#E2E9EF"),Margin=new(0,7) },
            Layout("Auto","*,Auto",(Text("Saved playlists",16,bold:true),0,0),(Text("Latest first",13,"#536C84"),0,1))
        }};
        if (!CanEdit) top.Children.Add(Explanation("Take the lead to open a playlist for the group."));
        name.TextChanged+=(_,_)=>RefreshSave();
        privacy.IsCheckedChanged+=(_,_)=>RefreshSave();
        Refresh();
        Dialog("Playlists",Layout("Auto,*","*",(top,0,0),(Scroll(rows),1,0)),()=>refreshBrowser=null,scroll:false);
        refreshBrowser=Refresh;
    }

    private static string SongCount(int count)=>count==1 ? "1 song" : $"{count} songs";

    private void FinishPlaylistChange()
    {
        CloseDialog();
        Persist();
        Draw();
        if (cloud?.Pending>0) nextSync=DateTime.UtcNow;
        if (localSync!=null) Poll();
    }

    private void ConfirmPlaylist(string title,string explanation,string action,Action confirm,bool danger=false)
    {
        var button=Btn(action,confirm);
        if (danger) button.Classes.Add("danger");
        Dialog(title,new StackPanel { Spacing=16,Children=
        {
            Explanation(explanation),Row(Btn("Cancel",PlaylistDialog,light:true),button)
        }});
    }

    private void OpenPlaylist(NamedPlaylist doc)
    {
        void Open()
        {
            try
            {
                if (!CanEdit) throw new InvalidOperationException("Take the lead to change the playlist.");
                var next=library.Playlists.Open(doc.Reference,forGroup:Online);
                if (Online) next.Validate();
                CloseDialog();
                named=doc.Reference;
                Change(next);
            }
            catch (Exception ex) { Fail(ex); }
        }
        bool unsaved=list.Current!=null && library.Playlists.Active(named)?.List.Matches(list)!=true;
        if (unsaved || Online)
            ConfirmPlaylist("Open playlist?", $"Open “{doc.Name}” and replace the current {(Online ? "group " : "")}playlist?"+
                (unsaved ? " Unsaved changes to the current list will be lost." : ""),"Open playlist",Open);
        else Open();
    }

    private void DeletePlaylist(StoredPlaylist entry)
    {
        var doc=entry.List;
        var effect=entry.Container!=null ? "This removes it from the Azure library for everyone." :
            entry.LocalOnly ? "This removes the saved copy on this device." : "This deletion will also sync with your local library group.";
        ConfirmPlaylist("Delete saved playlist?", $"Delete “{doc.Name}”? {effect} Songs and the current playlist will stay in place.",
            "Delete playlist",()=>
            {
                try
                {
                    if (entry.Container!=null) cloud!.DeletePlaylist(doc.Reference);
                    else library.Playlists.Delete(doc.Reference);
                    if (named?.Id==doc.Id) named=null;
                    FinishPlaylistChange();
                    if (!modal.IsVisible) PlaylistDialog();
                }
                catch (Exception ex) { Fail(ex); }
            },true);
    }

    private void SharePlaylist(NamedPlaylist doc)
    {
        ConfirmPlaylist("Share playlist?", $"Share “{doc.Name}” and all its songs with everyone in your Azure library? Future changes and deletions will sync.",
            "Share playlist",()=>
            {
                try { cloud!.SharePlaylist(doc.Reference); FinishPlaylistChange(); }
                catch (Exception ex) { Fail(ex); }
            });
    }
}
