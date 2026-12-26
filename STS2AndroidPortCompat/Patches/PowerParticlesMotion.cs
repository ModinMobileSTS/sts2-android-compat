using System;
using Godot;

namespace STS2Mobile.Patches;

internal static partial class PowerParticles
{
    // Keep Godot-generated 2D simulation: the Android backend can still batch
    // long preprocess intervals. A custom particle program loses that path.
    private static ParticleProcessMaterial Motion(ParticleProcessMaterial source, string texture, double lifetime)
    {
        const string art = "res://images/vfx/";
        const string generic = "res://images/packed/vfx/generic/";
        switch (texture)
        {
            case art + "vfx_molten_fist/ground_spark.png":
            case generic + "square_speck.png":
            case generic + "twinkle_star.png":
                // Falling stars and rising embers originally lose much of
                // their acceleration to the noise field. Fan out gently on
                // spawn, bend across the drift axis and bound travel instead.
                if (lifetime < 5 || source is not { ScaleCurve: CurveTexture, ColorRamp: GradientTexture1D,
                        TurbulenceInfluenceOverLife: CurveTexture, LifetimeRandomness: 0, InitialVelocityMin: 0,
                        InitialVelocityMax: 0, DampingMax: 0, RadialAccelMax: 0, TangentialAccelMax: 0,
                        OrbitVelocityMax: 0, DirectionalVelocityCurve: null, TurbulenceNoiseSpeedRandom: 2.56f,
                        TurbulenceInfluenceMin: 0.164f, TurbulenceInfluenceMax: 0.196f or 0.256f,
                        EmissionShape: ParticleProcessMaterial.EmissionShapeEnum.Box or ParticleProcessMaterial.EmissionShapeEnum.SphereSurface }) return null;
                float speed = source.Gravity.Length();
                if (speed < 1) return null;
                var drift = Ballistic(source);
                float cruise = Math.Clamp(speed * 0.6f, 24f, 112f);
                drift.Direction = source.Gravity / speed;
                drift.Spread = 34;
                drift.InitialVelocityMin = cruise * 0.45f;
                drift.InitialVelocityMax = cruise;
                drift.Gravity = drift.Direction * (cruise * 0.65f / (float)lifetime);
                drift.TangentialAccelMin = -cruise / (float)lifetime;
                drift.TangentialAccelMax = -drift.TangentialAccelMin;
                return drift;
            case art + "characters/regent_sparkle.png" when source is { EmissionShape: ParticleProcessMaterial.EmissionShapeEnum.Points,
                    EmissionPointTexture: not null, EmissionPointCount: > 0, OrbitVelocityCurve: not null, InitialVelocityMax: 1000 }:
            case art + "vfx_confetti/confetti_explosion_flash.png" when source is { InitialVelocityMax: 5000, DampingCurve: not null }:
            case art + "shared_use/ash_particle.png" when source is { EmissionShape: ParticleProcessMaterial.EmissionShapeEnum.Ring, InitialVelocityMax: 100 }:
            case "res://animations/vfx/vfx_sandy_impact/coin_impact_puffs.png" when source.InitialVelocityMax == 250:
                // Existing launch vectors, drag, orbit and random spread already
                // define the silhouette. Don't discard large birth offsets.
                if (Math.Abs(source.TurbulenceInitialDisplacementMin) > 1 || Math.Abs(source.TurbulenceInitialDisplacementMax) > 1) return null;
                return Ballistic(source);
            default: return null;
        }
    }

    internal static ParticleProcessMaterial Ballistic(ParticleProcessMaterial source)
    {
        var copy = (ParticleProcessMaterial)source.Duplicate();
        copy.TurbulenceInfluenceOverLife = null;
        copy.TurbulenceEnabled = false;
        return copy;
    }
}
