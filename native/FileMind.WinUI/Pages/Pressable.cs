using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace FileMind.Pages;

/// <summary>A tile or card made of pictures that can be pressed with the pointer, from the keyboard and by a screen reader.</summary>
public sealed partial class Pressable : Grid
{
    /// <summary>What is read out.</summary>
    public Func<string>? Spoken { get; set; }
    public Action? Press { get; set; }
    /// <summary>For things that can be ticked.</summary>
    public Func<bool>? Picked { get; set; }

    public Pressable()
    {
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        KeyDown += static (sender, e) =>
        {
            if (sender is not Pressable { Press: { } press } || e.Key is not (VirtualKey.Enter or VirtualKey.Space) || e.KeyStatus.WasKeyDown) return;
            e.Handled = true;
            press();
        };
    }

    /// <summary>Makes something that was drawn from pictures and text pressable.</summary>
    public static Pressable Around(FrameworkElement content, Func<string> spoken, Action press, Func<bool>? picked = null)
    {
        var it = new Pressable { Spoken = spoken, Press = press, Picked = picked, HorizontalAlignment = content.HorizontalAlignment, VerticalAlignment = content.VerticalAlignment };
        it.Children.Add(content);
        it.Tapped += (_, _) => press();
        return it;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed partial class Peer(Pressable owner) : FrameworkElementAutomationPeer(owner), IInvokeProvider, IToggleProvider
    {
        private TileVm? Tile => owner.Tag as TileVm;

        protected override string GetNameCore() => owner.Spoken?.Invoke() ?? Tile?.SpokenName ?? base.GetNameCore();
        protected override string GetClassNameCore() => nameof(Pressable);
        protected override AutomationControlType GetAutomationControlTypeCore() => Tile is null ? AutomationControlType.Button : AutomationControlType.ListItem;
        protected override object GetPatternCore(PatternInterface pattern) =>
            pattern == PatternInterface.Invoke || pattern == PatternInterface.Toggle && (Tile is not null || owner.Picked is not null) ? this : base.GetPatternCore(pattern);

        public void Invoke() => owner.DispatcherQueue.TryEnqueue(() => { if (Tile is { } tile) LibraryPage.Current?.OpenTile(tile); else owner.Press?.Invoke(); });
        public ToggleState ToggleState => (Tile?.Checked ?? owner.Picked?.Invoke()) == true ? ToggleState.On : ToggleState.Off;
        public void Toggle() => owner.DispatcherQueue.TryEnqueue(() => { if (Tile is { } tile) LibraryPage.Current?.ToggleCheck(tile); else owner.Press?.Invoke(); });
    }
}
