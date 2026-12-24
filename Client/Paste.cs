using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media;

namespace Worship;

public sealed partial class Stage
{
    internal Func<Task<string?>>? ReadSongClipboard
    {
        get; init;
    }

    private async Task PasteSong()
    {
        var original = modal.Child;
        string? text = null;
        try
        {
            if (ReadSongClipboard != null)
            {
                text = await ReadSongClipboard();
            }
            else if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                text = await clipboard.TryGetTextAsync();
            }
        }
        catch (Exception)
        {
            // Some platforms disallow programmatic reads. Offer a normal paste field.
        }

        if (disposed || modal.Child != original)
        {
            return;
        }

        void Open(string? value) => Editor(null, SongPaste.Parse(value ?? ""));
        try
        {
            Open(text);
        }
        catch (InvalidDataException ex)
        {
            var input = new TextBox
            {
                AcceptsReturn = true,
                Height = 260,
                TextWrapping = TextWrapping.Wrap,
                Watermark = UiStrings.PasteLyricsChordsOrChordPro,
                Text = text is { Length: <= Chart.MaxSourceLength } ? text : null
            };
            Dialog(UiStrings.PasteSong, new StackPanel
            {
                Spacing = 12,
                Children =
            {
                Explanation(ex.Message), input, Btn(UiStrings.CreateDraft,()=>
                {
                    try { Open(input.Text); }
                    catch (InvalidDataException problem) { Fail(problem); }
                },icon:"file-plus")
            }
            });
            input.Focus();
        }
    }
}
