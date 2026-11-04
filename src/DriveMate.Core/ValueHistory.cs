namespace DriveMate.Core;

/// <summary>Remembers recent values for the live graph, and forgets anything older than the window.</summary>
public sealed class ValueHistory(double windowSec)
{
    private readonly Dictionary<string, List<(double TimeSec, double Value)>> _series = [];

    public void Add(double timeSec, string id, double value)
    {
        if (!_series.TryGetValue(id, out List<(double TimeSec, double Value)>? points))
        {
            points = [];
            _series[id] = points;
        }

        points.Add((timeSec, value));
        points.RemoveAll(p => timeSec - p.TimeSec > windowSec);
    }

    /// <summary>Returns matching arrays: how many seconds ago each point was (as a negative number), and its value.</summary>
    public (double[] SecondsAgo, double[] Values) Get(string id, double nowSec)
    {
        if (!_series.TryGetValue(id, out List<(double TimeSec, double Value)>? points))
        {
            return ([], []);
        }

        return (points.Select(p => p.TimeSec - nowSec).ToArray(), points.Select(p => p.Value).ToArray());
    }

    public void Clear() => _series.Clear();
}
