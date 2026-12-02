using Kvn.Core;
using Xunit;
namespace Kvn.Tests;

/// The columns of the server table that a person already has saved (owner 2026-11-29: the core is a copy of the protocol, so it is optional now; the first design's widths were defaults, not choices).
public class ServerColumnsMigrationTests
{
    [Fact]
    public void A_file_saved_by_the_first_design_hides_the_core_and_takes_the_new_widths_but_keeps_real_choices()
    {
        // what the first design wrote: every column with its width, the core shown at 78, the flag 62, the name 220 (all defaults), and the person's own choices: the protocol at 130 (the column is never narrower than its pill, 104) and the port shown
        var old = "{\"country\":{\"w\":62,\"v\":true},\"name\":{\"w\":220,\"v\":true},\"proto\":{\"w\":130,\"v\":true},\"core\":{\"w\":78,\"v\":true},\"address\":{\"w\":170,\"v\":true},\"ping\":{\"w\":92,\"v\":true},\"speed\":{\"w\":104,\"v\":true},\"port\":{\"w\":70,\"v\":true}}";
        var cols = new ServerColumns(); cols.Load(old);
        Assert.False(cols.Core.Visible);                       // the copy of the protocol is gone
        Assert.Equal(40, cols.Country.Width); Assert.Equal(340, cols.Name.Width);   // the old defaults give way to the new ones
        Assert.Equal(250, cols.Proto.Width); Assert.False(cols.Proto.Manual); Assert.True(cols.Port.Visible);   // a width saved by an older design was a weight, not a choice: the column sizes itself; a shown column stays
    }

    [Fact]
    public void A_person_who_shows_the_core_again_keeps_it()
    {
        var cols = new ServerColumns(); cols.Core.Visible = true; cols.Core.Width = 100; cols.Core.Manual = true;   // dragged
        var again = new ServerColumns(); again.Load(cols.Save());
        Assert.True(again.Core.Visible); Assert.Equal(100, again.Core.Width); Assert.True(again.Core.Manual);
    }
}

public class ColumnResizeTests
{
    // the shown columns of the default table at a 1000 px window, left to right: the weights are the stored widths
    static readonly ServerColumns Cols = new();

    [Theory]
    [InlineData(1, 80)] [InlineData(1, -60)] [InlineData(2, 500)] [InlineData(2, -500)] [InlineData(3, 40)] [InlineData(0, 25)]
    public void Only_the_right_edge_moves_the_room_is_traded_with_the_right_neighbours_and_the_total_stays(int draggedAt, double dx)
    {
        var shown = Cols.All.Where(c => c.Visible && c.Key != "country").ToList(); var dragged = shown[draggedAt]; var right = shown.Skip(draggedAt + 1).ToList();
        var (newDragged, shares) = ColumnResize.Move(dragged.Width, dragged.MinWidth, right.Select(c => c.Width).ToArray(), right.Select(c => c.MinWidth).ToArray(), dx);
        Assert.Equal(dragged.Width + right.Sum(c => c.Width), newDragged + shares.Sum(), 6);                           // the table keeps its width
        Assert.True(newDragged >= dragged.MinWidth - 1e-9); for (int i = 0; i < right.Count; i++) Assert.True(shares[i] >= right[i].MinWidth - 1e-9);   // nothing below its readable minimum
        if (dx > 0 && right.Any(c => c.Width > c.MinWidth + 1)) Assert.True(newDragged > dragged.Width); if (dx < 0 && dragged.Width > dragged.MinWidth + 1) Assert.True(newDragged < dragged.Width);   // it moves the way it was dragged
    }

    [Fact]
    public void Dragging_far_to_the_right_stops_when_the_neighbours_reach_their_minimum()
    {
        var shown = Cols.All.Where(c => c.Visible && c.Key != "country").ToList(); var dragged = shown[1]; var right = shown.Skip(2).ToList();
        var (newDragged, shares) = ColumnResize.Move(dragged.Width, dragged.MinWidth, right.Select(c => c.Width).ToArray(), right.Select(c => c.MinWidth).ToArray(), 100000);
        for (int i = 0; i < right.Count; i++) Assert.Equal(right[i].MinWidth, shares[i], 6);
        Assert.Equal(dragged.Width + right.Sum(c => c.Width - c.MinWidth), newDragged, 6);
    }
}
