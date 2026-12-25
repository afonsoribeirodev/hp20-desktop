namespace Hp20.Core;

/// <summary>
/// Tells when the plate has warmed up to its target. Fires once per target, and not when the plate is
/// already there or has to cool down to it.
/// </summary>
public sealed class TargetAlarm
{
    // The plate settles around the target, so waiting for the exact value could take very long.
    private const int Margin = 2;

    private (int Target, Mode Mode, bool Fahrenheit)? _current;
    private bool _armed;

    public bool Update(Status status)
    {
        // Reflow moves its own target from stage to stage.
        if (!status.HasPresets)
        {
            Reset();
            return false;
        }
        var reached = status.Temperature >= status.TargetTemperature - Margin;
        var key = (status.TargetTemperature, status.Mode, status.Fahrenheit);
        if (_current != key)
        {
            _current = key;
            _armed = !reached;
            return false;
        }
        if (!_armed || !reached)
            return false;
        _armed = false;
        return true;
    }

    public void Reset() => (_current, _armed) = (null, false);
}
