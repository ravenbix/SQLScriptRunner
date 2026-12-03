namespace SqlScriptRunner.App.Tests;

/// <summary>The filter chips over a list: the Setup files, the Scripts of an Execution and the Scripts of a Validation. Plain C#.</summary>
public sealed class FilterBarTests
{
    private enum Fruit { All, Red, Long }

    private static FilterBar<string, Fruit> Bar() => new((item, filter) => filter == Fruit.Red ? item is "apple" or "cherry" : item.Length > 5,
        (Fruit.All, "Show every fruit"), (Fruit.Red, "Show only red fruit"), (Fruit.Long, "Show only long names"));

    [Fact]
    public void Each_chip_shows_its_filter_and_how_many_items_it_shows_and_the_first_chip_shows_all()
    {
        var bar = Bar();

        bar.Items = ["apple", "banana", "cherry", "fig"];

        Assert.Equal(["All 4", "Red 2", "Long 2"], bar.Chips.Select(c => c.Text));
        Assert.Equal(["Show every fruit", "Show only red fruit", "Show only long names"], bar.Chips.Select(c => c.Tip));
        Assert.Equal([true, false, false], bar.Chips.Select(c => c.IsOn));
        Assert.Equal(["apple", "banana", "cherry", "fig"], bar.Visible);
    }

    [Fact]
    public void A_chip_shows_only_the_items_of_its_filter_until_another_chip_is_chosen()
    {
        var bar = Bar();
        bar.Items = ["apple", "banana", "cherry", "fig"];

        bar.Chips[1].ShowCommand.Execute(null);

        Assert.Equal(Fruit.Red, bar.Value);
        Assert.Equal(["apple", "cherry"], bar.Visible);
        Assert.Equal([false, true, false], bar.Chips.Select(c => c.IsOn));
        Assert.True(bar.Shows("apple"));
        Assert.False(bar.Shows("banana"));

        bar.Chips[0].ShowCommand.Execute(null);

        Assert.Equal(["apple", "banana", "cherry", "fig"], bar.Visible);
        Assert.True(bar.Shows("banana"));
    }

    [Fact]
    public void Refresh_counts_again_after_the_items_change_in_place_and_tells_the_list_under_a_filter()
    {
        var items = new List<string> { "apple" };
        var bar = Bar();
        bar.Items = items;
        bar.Value = Fruit.Long;
        var changed = new List<string?>();
        bar.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        items.Add("banana");
        bar.Refresh();

        Assert.Equal(["All 2", "Red 1", "Long 1"], bar.Chips.Select(c => c.Text));
        Assert.Equal(["banana"], bar.Visible);
        Assert.Contains(nameof(bar.Visible), changed);
    }

    [Fact]
    public void Under_the_first_filter_the_visible_list_is_the_items_so_refresh_does_not_replace_it()
    {
        var items = new List<string> { "apple" };
        var bar = Bar();
        bar.Items = items;
        var changed = new List<string?>();
        bar.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        items.Add("banana");
        bar.Refresh();

        Assert.Same(items, bar.Visible);
        Assert.Equal("All 2", bar.Chips[0].Text);
        Assert.DoesNotContain(nameof(bar.Visible), changed);
    }
}
