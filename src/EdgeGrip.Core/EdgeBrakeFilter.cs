namespace EdgeGrip.Core;

public readonly record struct BrakeResult(bool Applied, PointI AdjustedCursor);

public sealed class EdgeBrakeFilter
{
    public const double VelocityBypassThresholdDpPerSec = 900.0;
    private const long MaxContinuousFrameGapMs = 100;

    private bool _hasAnchor;
    private PointI _lastOutputCursor;
    private long _lastTimestampMs;
    private double _residualX;
    private double _residualY;

    public BrakeResult FilterMove(
        PointI rawCursor,
        bool isInEnterZone,
        bool isDragging,
        int dpi,
        long timestampMs,
        AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        double strength = double.IsNaN(settings.EdgeBrakeStrength) || double.IsInfinity(settings.EdgeBrakeStrength)
            ? 0.0
            : Math.Clamp(settings.EdgeBrakeStrength, 0.0, 0.70);

        if (!settings.Enabled || !settings.EdgeBrakeEnabled || strength <= 0.0 || !isInEnterZone || isDragging)
        {
            _residualX = 0.0;
            _residualY = 0.0;
            _hasAnchor = true;
            _lastOutputCursor = rawCursor;
            _lastTimestampMs = timestampMs;
            return new BrakeResult(false, rawCursor);
        }

        if (!_hasAnchor)
        {
            _hasAnchor = true;
            _lastOutputCursor = rawCursor;
            _lastTimestampMs = timestampMs;
            _residualX = 0.0;
            _residualY = 0.0;
            return new BrakeResult(false, rawCursor);
        }

        long dtMs = timestampMs - _lastTimestampMs;
        if (dtMs <= 0 || dtMs > MaxContinuousFrameGapMs)
        {
            _lastOutputCursor = rawCursor;
            _lastTimestampMs = timestampMs;
            _residualX = 0.0;
            _residualY = 0.0;
            return new BrakeResult(false, rawCursor);
        }

        int dx = rawCursor.X - _lastOutputCursor.X;
        int dy = rawCursor.Y - _lastOutputCursor.Y;
        if (dx == 0 && dy == 0)
        {
            _lastTimestampMs = timestampMs;
            return new BrakeResult(false, rawCursor);
        }

        double scale = (dpi > 0 ? dpi : 96) / 96.0;
        double distDp = Math.Sqrt((double)dx * dx + (double)dy * dy) / scale;
        double speedDpPerSec = distDp * 1000.0 / dtMs;

        // Fast cross-window / cross-monitor flicks pass through 100% unbraked.
        if (speedDpPerSec >= VelocityBypassThresholdDpPerSec)
        {
            _residualX = 0.0;
            _residualY = 0.0;
            _lastOutputCursor = rawCursor;
            _lastTimestampMs = timestampMs;
            return new BrakeResult(false, rawCursor);
        }

        double keepFactor = 1.0 - strength;
        double accumX = _residualX + dx * keepFactor;
        double accumY = _residualY + dy * keepFactor;

        int stepX = (int)Math.Truncate(accumX);
        int stepY = (int)Math.Truncate(accumY);

        _residualX = accumX - stepX;
        _residualY = accumY - stepY;

        PointI adjusted = new(_lastOutputCursor.X + stepX, _lastOutputCursor.Y + stepY);
        _lastOutputCursor = adjusted;
        _lastTimestampMs = timestampMs;

        bool applied = adjusted != rawCursor;
        return new BrakeResult(applied, adjusted);
    }

    public void Reset()
    {
        _hasAnchor = false;
        _lastOutputCursor = default;
        _lastTimestampMs = 0;
        _residualX = 0.0;
        _residualY = 0.0;
    }
}
