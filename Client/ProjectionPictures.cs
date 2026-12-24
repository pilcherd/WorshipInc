using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;

namespace Worship;

// The preview owns its draft images. Cancel discards them without modifying the live output.
internal sealed class ProjectionPictures(string profile) : IDisposable
{
    private readonly Backgrounds general = new(profile);
    private readonly Dictionary<Guid, Bitmap> pictures = [];
    private readonly HashSet<Guid> draft = [];

    private string FileName(Guid id) => Path.Combine(profile, "Projection", id + ".png");

    public Bitmap? Get(ProjectionStyle style, Guid? song)
    {
        if (style.Background == Backdrop.SongBackground)
        {
            return general.Get(song);
        }

        if (style.Background != Backdrop.Image || style.Picture is not Guid id)
        {
            return null;
        }

        if (pictures.TryGetValue(id, out var loaded))
        {
            return loaded;
        }

        try
        {
            return pictures[id] = new Bitmap(FileName(id));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    public async Task<Guid?> Choose(IStorageProvider storage)
    {
        var files = await storage.OpenFilePickerAsync(new()
        {
            Title = UiStrings.ChooseAProjectionImage,
            FileTypeFilter = [new(UiStrings.Picture) { Patterns = ["*.png", "*.jpg", "*.jpeg"], AppleUniformTypeIdentifiers = ["public.png", "public.jpeg"] }]
        });
        if (files.Count == 0)
        {
            return null;
        }

        using var file = files[0];
        await using var stream = await file.OpenReadAsync();
        using var data = new MemoryStream();
        await stream.CopyToAsync(data);
        data.Position = 0;
        var id = Guid.NewGuid();
        pictures[id] = new Bitmap(data);
        draft.Add(id);
        return id;
    }

    public void Save(DisplaySettings settings)
    {
        foreach (var id in draft)
        {
            if (settings.Logo != id && settings.Style.Picture != id && settings.SongStyles.Values.All(s => s.Picture != id))
            {
                continue;
            }

            Directory.CreateDirectory(Path.Combine(profile, "Projection"));
            pictures[id].Save(FileName(id));
        }
    }

    public void Dispose()
    {
        general.Dispose();
        foreach (var bitmap in pictures.Values)
        {
            bitmap.Dispose();
        }

        pictures.Clear();
    }
}
