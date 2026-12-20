using AudioTunePro.Core.Models;

namespace AudioTunePro.Core.Services;

/// <summary>
/// Computes a safe preamp trim so that EQ boosts can't push the signal into
/// digital clipping (0 dBFS). Equalizer APO has no built-in lookahead/brickwall
/// limiter, so AudioTune Pro protects against clipping the reliable way real
/// graphic EQs use: measure the worst-case constructive boost across the curve
/// and pull the master gain down to compensate, ahead of time.
/// </summary>
public static class AutoGainLimiter
{
    /// <summary>
    /// Estimates the worst-case peak boost (in dB) the current curve could produce,
    /// accounting for adjacent graphic-EQ bands reinforcing each other at their
    /// shared crossover point (a fixed overlap factor for the standard Q used by
    /// <see cref="EqualizerApoConfigGenerator"/>'s GraphicEQ line).
    /// </summary>
    public const double AdjacentBandOverlap = 0.35;
    public const double ShelfOverlapWithBands = 0.5;

    /// <remarks>
    /// The same rule is applied to every band layout (10, 15 or 31 bands). The result is never below the largest
    /// single band gain, which is the highest point a <c>GraphicEQ</c> line drawn through the bands can reach,
    /// so it stays on the safe side whichever resolution is in use.
    /// </remarks>
    /// <param name="engine">The state to estimate.</param>
    /// <param name="externalGainDb">
    /// Gain added by the rest of the user's Equalizer APO config (its own <c>Preamp:</c> lines), which stacks on
    /// top of AudioTune Pro's preamp. Counting it keeps the limiter honest about the real total boost.
    /// </param>
    public static double EstimatePeakBoostDb(EqEngine engine, double externalGainDb = 0)
    {
        var gains = engine.Bands.Select(b => b.GainDb).ToArray();
        double worst = 0;

        for (int i = 0; i < gains.Length; i++)
        {
            double local = gains[i];
            if (i > 0) local += Math.Max(0, gains[i - 1]) * AdjacentBandOverlap;
            if (i < gains.Length - 1) local += Math.Max(0, gains[i + 1]) * AdjacentBandOverlap;
            worst = Math.Max(worst, local);
        }

        worst += Math.Max(0, engine.BassDb) * ShelfOverlapWithBands;
        worst += Math.Max(0, engine.TrebleDb) * ShelfOverlapWithBands;
        // The clarity presence peak / air shelf sit fully on top of whatever band is boosted at their frequency.
        worst += ClaritySettings.WorstCaseBoostDb(engine.Clarity?.Amount ?? 0);
        // The 3D surround subwoofer/tweeter shelves sit at the ends of the range, on top of the bands there.
        if (engine.Surround is { } surround) worst += SpatialPlan.SpeakerBoostDb(surround);
        worst += engine.PreampDb;
        worst += double.IsFinite(externalGainDb) ? externalGainDb : 0;

        return Math.Max(0, worst);
    }

    /// <summary>
    /// Returns the preamp trim (a value &lt;= 0 dB) to apply on top of the user's
    /// preamp so the estimated peak never exceeds <see cref="LimiterSettings.CeilingDb"/>.
    /// Returns 0 when protection is disabled or no trim is needed.
    /// </summary>
    public static double ComputeTrimDb(EqEngine engine, double externalGainDb = 0)
    {
        if (!engine.Limiter.AutoGainProtection) return 0;

        double peak = EstimatePeakBoostDb(engine, externalGainDb);
        double overshoot = peak - engine.Limiter.CeilingDb;
        return overshoot > 0 ? -overshoot : 0;
    }
}
