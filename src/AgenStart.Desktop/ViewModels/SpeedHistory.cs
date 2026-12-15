namespace AgenStart.Desktop.ViewModels;

/// <summary>
/// The last speeds measured for a download, oldest first, for the speed graph. Bounded, so a long
/// download keeps a constant cost; each change hands out a new snapshot so bindings redraw.
/// </summary>
public sealed class SpeedHistory
{
    public const int DefaultCapacity = 40;

    private readonly Queue<double> _samples;
    private readonly int _capacity;

    public SpeedHistory(int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 2);
        _capacity = capacity;
        _samples = new Queue<double>(capacity);
    }

    /// <summary>Oldest first; a new array after every change.</summary>
    public IReadOnlyList<double> Samples { get; private set; } = [];

    /// <summary>Adds one speed in bytes per second; negative or non-finite values are ignored.</summary>
    public bool Push(double bytesPerSecond)
    {
        if (!double.IsFinite(bytesPerSecond) || bytesPerSecond < 0)
        {
            return false;
        }

        if (_samples.Count == _capacity)
        {
            _samples.Dequeue();
        }

        _samples.Enqueue(bytesPerSecond);
        Samples = _samples.ToArray();
        return true;
    }

    public bool Clear()
    {
        if (_samples.Count == 0)
        {
            return false;
        }

        _samples.Clear();
        Samples = [];
        return true;
    }
}
