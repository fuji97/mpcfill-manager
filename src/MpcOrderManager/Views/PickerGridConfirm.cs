using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace MpcOrderManager.Views;

/// <summary>
/// Lets a picker dialog's result grid confirm the selected tile: clicking an already-selected
/// tile, double-clicking a tile, or pressing Enter acts exactly like the dialog's primary button
/// (same handler, same result, nothing while it is disabled).
/// </summary>
internal static class PickerGridConfirm
{
    public static void Attach(GridView grid, Func<Button?> primaryButton)
    {
        object? selectedAtPress = null;
        var lastConfirm = 0L;

        // Tapped arrives after the click has already selected the tile, so remember what was selected before it.
        grid.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => selectedAtPress = grid.SelectedItem), true);
        grid.Tapped += (_, e) =>
        {
            if (selectedAtPress is not null && TileOf(e.OriginalSource) == selectedAtPress) Confirm();
        };
        grid.DoubleTapped += (_, e) =>
        {
            if (TileOf(e.OriginalSource) is { } tile && tile == grid.SelectedItem) Confirm();
        };
        grid.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (e.Key != VirtualKey.Enter || grid.SelectedItem is null) return;
            e.Handled = true;
            Confirm();
        }), true);

        void Confirm()
        {
            // A double-click can raise both Tapped and DoubleTapped; only the first may confirm.
            var now = Environment.TickCount64;
            if (now - lastConfirm < 500) return;
            lastConfirm = now;

            // Invoking the real button keeps ContentDialog's own Primary result and PrimaryButtonClick path.
            if (primaryButton() is { IsEnabled: true } button
                && new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke)
            {
                invoke.Invoke();
            }
        }
    }

    private static object? TileOf(object source) => (source as FrameworkElement)?.DataContext;
}
