using Microsoft.UI.Xaml.Controls;

namespace FileMind;

// Reveal additions only. Corrections and final results replace pending words immediately.
internal sealed class SpokenWords
{
    private int generation;
    public void Stop() => generation++;

    public async void Show(TextBox box, string text)
    {
        var ticket = ++generation;
        var prefix = box.Text;
        var start = Pages.Anim.On && text.StartsWith(prefix, StringComparison.Ordinal) ? prefix.Length : text.Length;
        var next = Math.Max(start, text.Length - 48);
        while (next < text.Length)
        {
            var space = text.IndexOf(' ', next + 1);
            if (space < 0) break;
            box.Text = text[..space];
            box.SelectionStart = box.Text.Length;
            next = space;
            await Task.Delay(45);
            if (ticket != generation || !box.IsLoaded) return;
        }
        box.Text = text;
        box.SelectionStart = text.Length;
    }
}
