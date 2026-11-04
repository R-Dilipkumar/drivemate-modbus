using DriveMate.Core;

namespace DriveMate.Tests;

public class ValueHistoryTests
{
    [Fact]
    public void Points_are_returned_as_seconds_ago()
    {
        var history = new ValueHistory(windowSec: 60);
        history.Add(10, "speed", 100);
        history.Add(12, "speed", 200);

        (double[] secondsAgo, double[] values) = history.Get("speed", nowSec: 12);

        Assert.Equal(new double[] { -2, 0 }, secondsAgo);
        Assert.Equal(new double[] { 100, 200 }, values);
    }

    [Fact]
    public void Points_older_than_the_window_are_forgotten()
    {
        var history = new ValueHistory(windowSec: 60);
        history.Add(0, "speed", 1);
        history.Add(30, "speed", 2);
        history.Add(61, "speed", 3);

        (_, double[] values) = history.Get("speed", nowSec: 61);

        Assert.Equal(new double[] { 2, 3 }, values);
    }

    [Fact]
    public void Values_are_kept_apart_by_id()
    {
        var history = new ValueHistory(windowSec: 60);
        history.Add(0, "speed", 1);
        history.Add(0, "current", 2);

        Assert.Equal(new double[] { 1 }, history.Get("speed", 0).Values);
        Assert.Equal(new double[] { 2 }, history.Get("current", 0).Values);
    }

    [Fact]
    public void Unknown_value_and_clearing_both_give_empty_results()
    {
        var history = new ValueHistory(windowSec: 60);
        history.Add(0, "speed", 1);

        Assert.Empty(history.Get("nothing", 0).Values);

        history.Clear();

        Assert.Empty(history.Get("speed", 0).Values);
    }
}
