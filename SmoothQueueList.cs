// BY @YUZUCREATION
using System.Windows.Controls;
using System.Windows.Threading;

namespace Otobiyori;

public sealed class SmoothQueueList : ListBox
{
    public const double RowHeight = 51;

    internal void RevealTrack(object song) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
    {
        if (!IsVisible || SelectedItem != song || GetTemplateChild("ListScroll") is not LinearScrollViewer { ActualHeight: > 0 } scroll) return;
        var row = Items.IndexOf(song);
        if (row < 0) return;
        var top = row * RowHeight;
        if (top < scroll.VerticalOffset) scroll.MoveTo(top);
        else if (top + RowHeight > scroll.VerticalOffset + scroll.ViewportHeight)
            scroll.MoveTo(top + RowHeight - scroll.ViewportHeight);
    });
}
