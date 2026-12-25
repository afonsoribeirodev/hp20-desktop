using System.Globalization;
using System.Text;

namespace Hp20.Core;

public readonly record struct Sample(DateTime Time, int Temperature, int? Target, int Power, string Unit);

/// <summary>Recorded samples for the chart and the CSV export.</summary>
public sealed class History
{
    // About 14 hours at two samples per second.
    private const int Capacity = 100_000;
    private readonly List<Sample> _samples = [];

    public IReadOnlyList<Sample> Samples => _samples;

    public void Add(Sample sample)
    {
        // Mixing units in one curve would be meaningless.
        if (_samples.Count > 0 && _samples[^1].Unit != sample.Unit)
            _samples.Clear();
        if (_samples.Count >= Capacity)
            _samples.RemoveRange(0, Capacity / 10);
        _samples.Add(sample);
    }

    public void Clear() => _samples.Clear();

    public string ToCsv()
    {
        var csv = new StringBuilder("time,elapsed_s,temperature,target,unit,power_w\n");
        foreach (var s in _samples)
            csv.Append(CultureInfo.InvariantCulture,
                $"{s.Time:yyyy-MM-dd HH:mm:ss.fff},{(s.Time - _samples[0].Time).TotalSeconds:0.000},{s.Temperature},{s.Target},{s.Unit},{s.Power}\n");
        return csv.ToString();
    }
}
