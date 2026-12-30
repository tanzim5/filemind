using FileMind.Core;
using Microsoft.UI.Xaml;

namespace FileMind.Pages;

/// <summary>Going through takes one by one: P keeps, X rejects, and the next one comes up. A rejected file is only marked;
/// what happens to it is decided at the end, for all of them together.</summary>
public sealed partial class ViewerPage
{
    // Marks are saved one after the other, so a quick run through hundreds of files never has to wait for the engine.
    private static Task _saving = Task.CompletedTask;
    /// <summary>Rejected since the last look through them.</summary>
    internal static HashSet<int> RejectedNow { get; } = [];

    private void Keep_Click(object sender, RoutedEventArgs e) => Mark(TagInfo.Kept);
    private void Reject_Click(object sender, RoutedEventArgs e) => Mark(TagInfo.Rejected);

    /// <summary>Marks the file on screen and shows the next one. The same key again takes the mark off and stays.</summary>
    private void Mark(string mark)
    {
        var item = _item;
        var other = mark == TagInfo.Kept ? TagInfo.Rejected : TagInfo.Kept;
        var off = item.Has(mark);
        SetMark(item, off ? null : mark);
        _saving = SaveMarkAsync(_saving, item, off ? [] : [mark], off ? [mark] : [other]);
        ShowMark();
        if (off) return;
        if (_index < _siblings.Count - 1) Show(_index + 1);
        else _ = Toast(RejectedNow.Count > 0 ? $"That was the last one. {RejectedNow.Count:N0} rejected." : "That was the last one.");
    }

    private static void SetMark(FileItem item, string? mark)
    {
        item.Tags.RemoveAll(t => t is TagInfo.Kept or TagInfo.Rejected);
        if (mark is not null) item.Tags.Add(mark);
        if (mark == TagInfo.Rejected) RejectedNow.Add(item.Id); else RejectedNow.Remove(item.Id);
        LibraryPage.Current?.MarksChanged(item.Id);
    }

    private async Task SaveMarkAsync(Task before, FileItem item, string[] add, string[] remove)
    {
        await before;
        try { await Api.TagFilesAsync([item.Id], add, remove, quiet: true); }
        catch (Exception ex)
        {
            App.Log("viewer-mark", ex, ex.Message);
            SetMark(item, null);
            if (IsLoaded) { ShowMark(); await Toast($"Couldn't mark {item.Name}."); }
        }
    }

    /// <summary>The mark of the file on screen, in the corner of the stage and on the buttons.</summary>
    private void ShowMark()
    {
        var (kept, rejected) = (_item.Has(TagInfo.Kept), _item.Has(TagInfo.Rejected));
        MarkPill.Visibility = kept || rejected ? Visibility.Visible : Visibility.Collapsed;
        MarkIcon.Kind = kept ? "check" : "close";
        MarkIcon.Foreground = kept ? TileVm.KeptBrush : TileVm.RejectedBrush;
        MarkText.Text = kept ? TagInfo.Kept : TagInfo.Rejected;
        if (kept) KeepIcon.Foreground = TileVm.KeptBrush; else KeepIcon.ResetColor();
        if (rejected) RejectIcon.Foreground = TileVm.RejectedBrush; else RejectIcon.ResetColor();
    }

    /// <summary>Screenshot helper: rejects two, keeps one.</summary>
    internal async Task DevMarksAsync(Func<Task> undo)
    {
        void Say(string what) => App.Log("dev-marks", null, $"{what}: file {_index + 1} of {_siblings.Count}, tags {string.Join(",", _item.Tags)}, rejected {RejectedNow.Count}");
        foreach (var m in new[] { TagInfo.Rejected, TagInfo.Kept, TagInfo.Rejected }) { FrameWatch.Mark(m); Mark(m); await Task.Delay(700); Say(m); }
        FrameWatch.Mark("undo a mark"); await undo(); await Task.Delay(700); Say("undo");
        Mark(TagInfo.Rejected); await Task.Delay(700); Say(TagInfo.Rejected);
        FrameWatch.Mark("looked at");
        Prev_Click(this, new RoutedEventArgs());
        await Task.Delay(700); Say("back");
    }
}
