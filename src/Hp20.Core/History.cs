namespace Hp20.Core;

public readonly record struct Sample(DateTime Time, int Temperature, int? Target, int Power, string Unit);

/// <summary>Recorded samples for the chart.</summary>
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
}
