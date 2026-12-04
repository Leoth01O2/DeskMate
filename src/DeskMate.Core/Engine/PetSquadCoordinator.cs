using DeskMate.Core.Models;
using DeskMate.Core.Services;

namespace DeskMate.Core.Engine;

/// <summary>
/// Coordinates multi-pet physical knockback collisions and friendly crossing-path greetings
/// across all active <see cref="PetStateMachine"/> instances on the desktop.
/// </summary>
public sealed class PetSquadCoordinator
{
    private const double BumpCooldownSeconds = 0.45;
    private const double SocialCooldownSeconds = 18.0;

    private readonly IRandomSource _random;
    private readonly Dictionary<(int A, int B), double> _bumpCooldowns = [];
    private readonly Dictionary<(int A, int B), double> _socialCooldowns = [];
    private readonly List<(int A, int B)> _keysScratch = [];

    /// <summary>Initializes a new instance of <see cref="PetSquadCoordinator"/>.</summary>
    public PetSquadCoordinator(IRandomSource random)
    {
        _random = random ?? throw new ArgumentNullException(nameof(random));
    }

    /// <summary>Clears pair cooldown trackers (e.g., when squad membership changes).</summary>
    public void Reset()
    {
        _bumpCooldowns.Clear();
        _socialCooldowns.Clear();
    }

    /// <summary>
    /// Evaluates collisions and social encounters across active pets for the current simulation tick.
    /// </summary>
    public void Update(
        double dtSeconds,
        IReadOnlyList<PetStateMachine> pets,
        MonitorDescriptor monitor,
        AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(pets);
        ArgumentNullException.ThrowIfNull(monitor);
        ArgumentNullException.ThrowIfNull(settings);

        if (pets.Count <= 1)
        {
            return;
        }

        double dt = double.IsFinite(dtSeconds) ? Math.Clamp(dtSeconds, 0.0, 0.10) : 0.0;
        DecrementCooldowns(_bumpCooldowns, dt);
        DecrementCooldowns(_socialCooldowns, dt);

        double dpi = double.IsFinite(monitor.DpiScale) ? Math.Clamp(monitor.DpiScale, 0.5, 4.0) : 1.0;

        for (int i = 0; i < pets.Count; i++)
        {
            for (int j = i + 1; j < pets.Count; j++)
            {
                PetStateMachine a = pets[i];
                PetStateMachine b = pets[j];
                if (a.State == PetState.Drag || b.State == PetState.Drag)
                {
                    continue;
                }

                (int A, int B) pair = (i, j);
                double dx = b.BottomCenterX - a.BottomCenterX;
                double dy = b.BottomCenterY - a.BottomCenterY;
                if (!double.IsFinite(dx) || !double.IsFinite(dy) ||
                    !double.IsFinite(a.VelocityX) || !double.IsFinite(a.VelocityY) ||
                    !double.IsFinite(b.VelocityX) || !double.IsFinite(b.VelocityY))
                {
                    continue;
                }

                (double aHalfW, double aHeight) = a.GetCollisionExtents(dpi);
                (double bHalfW, double bHeight) = b.GetCollisionExtents(dpi);

                if (TryResolveBumpCollision(pair, a, b, dx, aHalfW, aHeight, bHalfW, bHeight, dpi, monitor, settings))
                {
                    continue;
                }

                TryTriggerSocialEncounter(pair, a, b, dx, dy, aHalfW, bHalfW, dpi);
            }
        }
    }

    private bool TryResolveBumpCollision(
        (int A, int B) pair,
        PetStateMachine a,
        PetStateMachine b,
        double dx,
        double aHalfW,
        double aHeight,
        double bHalfW,
        double bHeight,
        double dpi,
        MonitorDescriptor monitor,
        AppSettings settings)
    {
        if (_bumpCooldowns.ContainsKey(pair))
        {
            return false;
        }

        bool eitherAirborneOrFast =
            a.State == PetState.Fall ||
            b.State == PetState.Fall ||
            Math.Abs(a.VelocityX) > 220.0 * dpi ||
            Math.Abs(b.VelocityX) > 220.0 * dpi;

        if (!eitherAirborneOrFast)
        {
            return false;
        }

        double aCenterY = a.BottomCenterY - (aHeight * 0.42);
        double bCenterY = b.BottomCenterY - (bHeight * 0.42);
        double maxHoriz = (aHalfW + bHalfW) * 0.92;
        double maxVert = (aHeight + bHeight) * 0.36;

        if (Math.Abs(dx) > maxHoriz || Math.Abs(aCenterY - bCenterY) > maxVert)
        {
            return false;
        }

        double speedA = Math.Sqrt((a.VelocityX * a.VelocityX) + (a.VelocityY * a.VelocityY));
        double speedB = Math.Sqrt((b.VelocityX * b.VelocityX) + (b.VelocityY * b.VelocityY));
        if (speedA + speedB < 230.0 * dpi)
        {
            return false;
        }

        bool aIsAttacker = speedA >= speedB;
        PetStateMachine attacker = aIsAttacker ? a : b;
        PetStateMachine defender = aIsAttacker ? b : a;

        double dirToDefender = defender.BottomCenterX >= attacker.BottomCenterX ? 1.0 : -1.0;
        if (Math.Abs(defender.BottomCenterX - attacker.BottomCenterX) < 1.0)
        {
            dirToDefender = aIsAttacker ? 1.0 : -1.0;
        }

        double impactSpeed = Math.Max(speedA, speedB);
        double transferSpeed = Math.Clamp(impactSpeed * 0.62, 260.0 * dpi, 1450.0 * dpi);
        double upwardBoost = -Math.Max(340.0 * dpi, transferSpeed * 0.54);

        defender.ApplyCompanionKnockback(
            dirToDefender * transferSpeed,
            upwardBoost,
            monitor,
            allowLaunchFall: settings.EnableThrowBounce,
            emitBubble: true);

        attacker.DeflectVelocityAfterHit(
            -dirToDefender * Math.Max(180.0 * dpi, transferSpeed * 0.44),
            -Math.Max(210.0 * dpi, Math.Abs(attacker.VelocityY) * 0.52),
            monitor);

        _bumpCooldowns[pair] = BumpCooldownSeconds;
        _socialCooldowns[pair] = Math.Max(_socialCooldowns.GetValueOrDefault(pair), 6.0);
        return true;
    }

    private void TryTriggerSocialEncounter(
        (int A, int B) pair,
        PetStateMachine a,
        PetStateMachine b,
        double dx,
        double dy,
        double aHalfW,
        double bHalfW,
        double dpi)
    {
        if (_socialCooldowns.ContainsKey(pair))
        {
            return;
        }

        if (!IsCalmForGreeting(a.State) || !IsCalmForGreeting(b.State))
        {
            return;
        }

        if (a.State != PetState.Walk && b.State != PetState.Walk)
        {
            return;
        }

        double absDx = Math.Abs(dx);
        double minGreetDist = 22.0 * dpi;
        double maxGreetDist = aHalfW + bHalfW + (34.0 * dpi);
        if (Math.Abs(dy) > 18.0 * dpi || absDx < minGreetDist || absDx > maxGreetDist)
        {
            return;
        }

        _socialCooldowns[pair] = SocialCooldownSeconds;
        if (_random.NextDouble() >= 0.72)
        {
            return;
        }

        bool playSpecial = a.SupportsSpecialClips && b.SupportsSpecialClips && _random.NextDouble() < 0.35;
        bool bubbleOnA = _random.NextDouble() < 0.55;

        a.TriggerCompanionGreeting(b.BottomCenterX, playSpecial, emitGreetBubble: bubbleOnA);
        b.TriggerCompanionGreeting(a.BottomCenterX, playSpecial, emitGreetBubble: false);
    }

    private static bool IsCalmForGreeting(PetState state) =>
        state is PetState.Idle or PetState.Walk or PetState.Sit or PetState.Happy;

    private void DecrementCooldowns(Dictionary<(int A, int B), double> map, double dt)
    {
        if (map.Count == 0)
        {
            return;
        }

        _keysScratch.Clear();
        foreach ((int A, int B) key in map.Keys)
        {
            _keysScratch.Add(key);
        }

        foreach ((int A, int B) key in _keysScratch)
        {
            double next = map[key] - dt;
            if (next <= 0.0)
            {
                map.Remove(key);
            }
            else
            {
                map[key] = next;
            }
        }
    }
}
