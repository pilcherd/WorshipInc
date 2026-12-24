using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;

namespace Worship;

public sealed class Backgrounds(string folder) : IDisposable
{
    private string PathFor(Guid? id) => Path.Combine(folder, (id?.ToString() ?? "default") + ".image");

    private string? current;

    public Bitmap? Image
    {
        get; private set;
    }

    public bool Has(Guid? id) => File.Exists(PathFor(id));

    public Bitmap Get(Guid? song)
    {
        string path = PathFor(Has(song) ? song : null);
        if (current == path && Image != null)
        {
            return Image;
        }

        Bitmap next;
        try
        {
            using Stream input = File.Exists(path) ? File.OpenRead(path) :
                AssetLoader.Open(new Uri("avares://Client/Sea.png"));
            next = new Bitmap(input);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
            using var input = AssetLoader.Open(new Uri("avares://Client/Sea.png"));
            next = new Bitmap(input);
        }

        current = path;
        Image?.Dispose();
        return Image = next;
    }

    public async Task Choose(IStorageProvider storage, Guid? song)
    {
        var files = await storage.OpenFilePickerAsync(new()
        {
            Title = UiStrings.ChooseABackground,
            FileTypeFilter = [new(UiStrings.Picture) { Patterns = ["*.png", "*.jpg", "*.jpeg"], AppleUniformTypeIdentifiers = ["public.png", "public.jpeg"] }]
        });
        if (files.Count == 0)
        {
            return;
        }

        using var file = files[0];
        await using var stream = await file.OpenReadAsync();
        await Store(stream, song);
    }

    public async Task Store(Stream stream, Guid? song)
    {
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        copy.Position = 0;
        using var resized = Bitmap.DecodeToWidth(copy, 1920);
        if (resized == null)
        {
            throw new InvalidDataException(UiStrings.ChooseAValidJPEGOrPNGImage);
        }

        var fileName = PathFor(song);
        resized.Save(fileName + ".png");
        File.Move(fileName + ".png", fileName, true);
        current = null;
    }

    public void Reset(Guid? id)
    {
        File.Delete(PathFor(id));
        current = null;
    }

    public void Dispose() => Image?.Dispose();
}
