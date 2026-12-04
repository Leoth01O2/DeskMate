namespace DeskMate.Core.Engine;

/// <summary>
/// Shared finite-safe numeric and geometry helpers for sprite physics simulation.
/// </summary>
internal static class PetMotionMath
{
    public static double SafeDpi(double rawDpiScale) =>
        double.IsFinite(rawDpiScale) ? Math.Clamp(rawDpiScale, 0.5, 4.0) : 1.0;

    public static double FiniteOr(double value, double fallback) =>
        double.IsFinite(value) ? value : fallback;

    public static double ClampCenter(double value, double min, double max)
    {
        if (!double.IsFinite(min) || !double.IsFinite(max))
        {
            return 0.0;
        }

        if (min >= max)
        {
            return (min + max) * 0.5;
        }

        return double.IsFinite(value) ? Math.Clamp(value, min, max) : (min + max) * 0.5;
    }

    public static double ClampPreferMax(double value, double min, double max)
    {
        if (!double.IsFinite(max))
        {
            return 0.0;
        }

        if (!double.IsFinite(min) || min >= max)
        {
            return max;
        }

        return double.IsFinite(value) ? Math.Clamp(value, min, max) : max;
    }

    public static double Hypot(double x, double y) => Math.Sqrt((x * x) + (y * y));

    public static double WrapAngleRadians(double angle)
    {
        if (!double.IsFinite(angle))
        {
            return 0.0;
        }

        while (angle > Math.PI) angle -= Math.Tau;
        while (angle < -Math.PI) angle += Math.Tau;
        return angle;
    }
}

/// <summary>
/// Fixed-capacity ring buffer estimating release throw velocity smoothly from recent drag samples.
/// </summary>
internal sealed class DragVelocityEstimator
{
    private const double SampleWindowSeconds = 0.095;

    private readonly (double X, double Y, double TimeSec)[] _samples = new (double, double, double)[12];
    private int _head;
    private int _count;

    public void Reset()
    {
        _head = 0;
        _count = 0;
    }

    public void Record(double x, double y, double timeSec)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(timeSec))
        {
            return;
        }

        _samples[_head] = (x, y, timeSec);
        _head = (_head + 1) % _samples.Length;
        if (_count < _samples.Length)
        {
            _count++;
        }
    }

    public (double Vx, double Vy) ComputeThrowVelocity(double dpi, double fallbackVx, double fallbackVy, double maxThrowSpeedDipPerSec)
    {
        // Require at least two UpdateDrag samples beyond StartDrag so single-step jumps do not slingshot unintentionally.
        if (_count < 3)
        {
            return (0, 0);
        }

        int newestIdx = (_head - 1 + _samples.Length) % _samples.Length;
        (double x1, double y1, double t1) = _samples[newestIdx];

        int anchorIdx = newestIdx;
        double peakVx = 0;
        double peakVy = 0;
        double bestSegSpeed = 0;

        for (int offset = 1; offset < _count - 1; offset++)
        {
            int idx = (_head - 1 - offset + (_samples.Length * 2)) % _samples.Length;
            int prevIdx = (_head - offset + (_samples.Length * 2)) % _samples.Length;
            (double px, double py, double pt) = _samples[idx];
            (double nx, double ny, double nt) = _samples[prevIdx];

            double segDt = nt - pt;
            if (t1 - pt <= SampleWindowSeconds && segDt >= 0.002)
            {
                double svx = (nx - px) / segDt;
                double svy = (ny - py) / segDt;
                double segSpeed = PetMotionMath.Hypot(svx, svy);
                if (segSpeed > bestSegSpeed)
                {
                    bestSegSpeed = segSpeed;
                    peakVx = svx;
                    peakVy = svy;
                }
            }

            if (t1 - pt <= SampleWindowSeconds)
            {
                anchorIdx = idx;
            }
            else
            {
                break;
            }
        }

        (double x0, double y0, double t0) = _samples[anchorIdx];
        double windowDt = t1 - t0;
        double avgVx = windowDt >= 0.003 ? (x1 - x0) / windowDt : PetMotionMath.FiniteOr(fallbackVx, 0);
        double avgVy = windowDt >= 0.003 ? (y1 - y0) / windowDt : PetMotionMath.FiniteOr(fallbackVy, 0);

        double maxCap = maxThrowSpeedDipPerSec * dpi;
        double vx = (avgVx * 0.55) + (peakVx * 0.45);
        double vy = (avgVy * 0.55) + (peakVy * 0.45);

        double mag = PetMotionMath.Hypot(vx, vy);
        if (mag > maxCap && mag > 0.001)
        {
            double scale = maxCap / mag;
            vx *= scale;
            vy *= scale;
        }

        return (PetMotionMath.FiniteOr(vx, 0), PetMotionMath.FiniteOr(vy, 0));
    }
}
