// SPDX-License-Identifier: GPL-3.0-or-later
// Physically based springs. A Dynamic Island morphs constantly (a toast
// arrives while the island is still growing for music), so every animated
// dimension is a damped harmonic oscillator that keeps its velocity when its
// target moves: no kink when an animation is retargeted mid-flight.

namespace Island.Core;

public readonly record struct SpringParams(double Stiffness, double DampingRatio)
{
    /// <summary>Gentle, almost no bounce.</summary>
    public static readonly SpringParams Smooth = new(170, 0.86);
    /// <summary>The island's default: a small, lively bounce.</summary>
    public static readonly SpringParams Normal = new(290, 0.74);
    /// <summary>Quick and firm.</summary>
    public static readonly SpringParams Snappy = new(420, 0.80);

    public static SpringParams For(MotionStyle style) => style switch
    {
        MotionStyle.Smooth => Smooth,
        MotionStyle.Snappy => Snappy,
        _ => Normal,
    };
}

public enum MotionStyle { Smooth, Normal, Snappy }

public sealed class Spring
{
    const double Substep = 1.0 / 240;
    const double RestVelocity = 0.5;
    const double RestDistance = 0.25;

    double _stiffness;
    double _damping;

    public Spring(double value, SpringParams p)
    {
        Value = Target = value;
        Configure(p);
    }

    public double Value { get; private set; }
    public double Target { get; set; }
    public double Velocity { get; private set; }

    public bool Settled => Math.Abs(Velocity) < RestVelocity && Math.Abs(Target - Value) < RestDistance;

    public void Configure(SpringParams p)
    {
        _stiffness = p.Stiffness;
        _damping = 2 * p.DampingRatio * Math.Sqrt(p.Stiffness);
    }

    public void Jump(double value)
    {
        Value = Target = value;
        Velocity = 0;
    }

    /// <summary>Advance by <paramref name="dt"/> seconds (semi-implicit Euler in small substeps: stable).</summary>
    public void Step(double dt)
    {
        var remaining = Math.Min(dt, 0.1); // a stalled frame must not fling the island
        while (remaining > 0)
        {
            var h = Math.Min(Substep, remaining);
            var force = -_stiffness * (Value - Target) - _damping * Velocity;
            Velocity += force * h;
            Value += Velocity * h;
            remaining -= h;
        }
        if (Settled)
        {
            Value = Target;
            Velocity = 0;
        }
    }
}

/// <summary>Named springs that move together; the UI steps them once per frame while any moves.</summary>
public sealed class SpringSet
{
    readonly Dictionary<string, Spring> _springs = new();
    SpringParams _params;

    public SpringSet(SpringParams p, params (string Name, double Value)[] initial)
    {
        _params = p;
        foreach (var (name, value) in initial)
            _springs[name] = new Spring(value, p);
    }

    public double this[string name] => _springs[name].Value;

    public bool Settled => _springs.Values.All(s => s.Settled);

    public void Configure(SpringParams p)
    {
        _params = p;
        foreach (var s in _springs.Values)
            s.Configure(p);
    }

    /// <summary>Set targets; with <paramref name="immediate"/> the values jump there (reduced motion, first frame).</summary>
    public void SetTargets(IReadOnlyDictionary<string, double> targets, bool immediate = false)
    {
        foreach (var (name, value) in targets)
        {
            if (!_springs.TryGetValue(name, out var s))
                _springs[name] = s = new Spring(value, _params);
            if (immediate)
                s.Jump(value);
            else
                s.Target = value;
        }
    }

    public void Step(double dt)
    {
        foreach (var s in _springs.Values)
            s.Step(dt);
    }
}
