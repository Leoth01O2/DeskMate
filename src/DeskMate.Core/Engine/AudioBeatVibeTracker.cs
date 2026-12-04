namespace DeskMate.Core.Engine;

/// <summary>
/// Tracks visual-only vertical bounce and subtle tilt rhythmically synchronized with system audio peaks.
/// </summary>
internal sealed class AudioBeatVibeTracker
{
    private double _avgEnergy;
    private double _smoothEnergy;
    private double _beatImpulse;
    private double _beatCooldown;
    private double _beatSign = 1.0;
    private double _groovePhase;

    public double VisualLiftPx { get; private set; }
    public double VisualTiltRad { get; private set; }
    public bool IsVibing { get; private set; }

    public void Reset()
    {
        _avgEnergy = 0;
        _smoothEnergy = 0;
        _beatImpulse = 0;
        _beatCooldown = 0;
        VisualLiftPx = 0;
        VisualTiltRad = 0;
        IsVibing = false;
    }

    public void Update(double dt, double dpi, double rawPeak, bool enabled, bool eligibleState)
    {
        if (!enabled)
        {
            Reset();
            return;
        }

        double peak = Math.Clamp(double.IsFinite(rawPeak) ? rawPeak : 0.0, 0.0, 1.0);
        if (_beatCooldown > 0)
        {
            _beatCooldown = Math.Max(0.0, _beatCooldown - dt);
        }

        if (!eligibleState)
        {
            _beatImpulse = Math.Max(0.0, _beatImpulse - (dt * 6.5));
            double decay = Math.Exp(-dt * 18.0);
            VisualLiftPx = VisualLiftPx * decay < 0.05 ? 0.0 : VisualLiftPx * decay;
            VisualTiltRad = Math.Abs(VisualTiltRad * decay) < 0.003 ? 0.0 : VisualTiltRad * decay;
            IsVibing = false;
            return;
        }

        double smoothRate = peak > _smoothEnergy ? 18.0 : 5.5;
        _smoothEnergy += (peak - _smoothEnergy) * (1.0 - Math.Exp(-dt * smoothRate));
        _avgEnergy += (peak - _avgEnergy) * (1.0 - Math.Exp(-dt * 2.8));

        if (peak >= 0.075 &&
            peak > (_avgEnergy * 1.24) + 0.03 &&
            _beatCooldown <= 0.0)
        {
            double punch = Math.Clamp((peak - _avgEnergy) * 2.4, 0.55, 1.0);
            _beatImpulse = Math.Max(_beatImpulse, punch);
            _beatSign = -_beatSign;
            _beatCooldown = 0.21;
        }

        _beatImpulse = Math.Max(0.0, _beatImpulse - (dt * 4.2));
        if (_smoothEnergy >= 0.05)
        {
            _groovePhase = (_groovePhase + (dt * 7.8)) % Math.Tau;
        }

        double beatBounce = _beatImpulse * (2.0 - _beatImpulse);
        double grooveBounce = _smoothEnergy >= 0.06
            ? Math.Max(0.0, Math.Sin(_groovePhase)) * Math.Clamp(_smoothEnergy, 0.0, 0.45) * 4.2
            : 0.0;
        double liftDip = (beatBounce * 6.5) + grooveBounce;
        double targetLiftPx = Math.Clamp(liftDip * dpi, 0.0, 10.0 * dpi);
        double grooveTilt = _smoothEnergy >= 0.06 ? Math.Sin(_groovePhase * 0.5) * 0.032 : 0.0;
        double targetTiltRad = (_beatSign * 0.095 * _beatImpulse) + grooveTilt;

        double settleFactor = 1.0 - Math.Exp(-dt * 24.0);
        VisualLiftPx += (targetLiftPx - VisualLiftPx) * settleFactor;
        VisualTiltRad += (targetTiltRad - VisualTiltRad) * settleFactor;

        if (VisualLiftPx < 0.08 && targetLiftPx < 0.05)
        {
            VisualLiftPx = 0.0;
        }

        if (Math.Abs(VisualTiltRad) < 0.003 && Math.Abs(targetTiltRad) < 0.002)
        {
            VisualTiltRad = 0.0;
        }

        IsVibing = VisualLiftPx >= 0.20 || Math.Abs(VisualTiltRad) >= 0.005 || _smoothEnergy >= 0.05;
    }
}
