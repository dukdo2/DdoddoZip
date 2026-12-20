namespace DdoddoZip.Core;

/// <summary>
/// Remaining-time estimate for a long job. Speed is the average over a sliding window of recent
/// samples, so one fast or slow stretch does not make the number jump. Pure: the caller supplies
/// the clock, so it can be tested without waiting.
/// </summary>
public sealed class EtaEstimator
{
    private readonly double _windowSeconds;
    private readonly double _minSpan;
    private readonly Queue<(double Seconds, ulong Bytes)> _samples = new();

    /// <param name="windowSeconds">How far back the speed average looks.</param>
    /// <param name="minSpanSeconds">Shortest stretch of samples trusted for a speed.</param>
    public EtaEstimator(double windowSeconds = 5, double minSpanSeconds = 0.5)
    {
        _windowSeconds = windowSeconds;
        _minSpan = minSpanSeconds;
    }

    /// <summary>Average bytes per second over the window, or null while it is unknown (start, stalled).</summary>
    public double? BytesPerSecond { get; private set; }

    /// <summary>
    /// Adds a sample and returns the time left, or null when it cannot be told yet: nothing done,
    /// total unknown, or no progress across the window. A finished job returns <see cref="TimeSpan.Zero"/>.
    /// </summary>
    /// <param name="nowSeconds">Seconds on any steady clock (only differences matter).</param>
    public TimeSpan? Update(double nowSeconds, ulong completedBytes, ulong totalBytes)
    {
        BytesPerSecond = null;
        if (totalBytes == 0) return null;
        if (completedBytes >= totalBytes)
        {
            _samples.Clear();
            return TimeSpan.Zero;
        }

        // A counter that goes backwards (a new phase) starts the average over.
        if (_samples.Count > 0 && completedBytes < _samples.Last().Bytes) _samples.Clear();
        _samples.Enqueue((nowSeconds, completedBytes));
        while (_samples.Count > 2 && nowSeconds - _samples.Peek().Seconds > _windowSeconds) _samples.Dequeue();

        var first = _samples.Peek();
        var span = nowSeconds - first.Seconds;
        if (span < _minSpan || completedBytes <= first.Bytes) return null;

        var speed = (completedBytes - first.Bytes) / span;
        BytesPerSecond = speed;
        return TimeSpan.FromSeconds((totalBytes - completedBytes) / speed);
    }

    public void Reset()
    {
        _samples.Clear();
        BytesPerSecond = null;
    }
}
