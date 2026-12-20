using AudioTunePro.Core.Models;

namespace AudioTunePro.Core.Services;

/// <summary>
/// The numbers behind spatial stereo and 3D surround for one surround-resolved <see cref="SurroundSettings"/>, shared by
/// <see cref="EqualizerApoConfigGenerator"/> (which writes them) and the limiter (which needs their worst-case gain),
/// so the two cannot disagree.
/// <para>
/// With M = (L+R)/2 and S = (L−R)/2 the output is
/// <c>L' = FrontLeft·(Center·M + Width·S) + Ambience·S_rear</c> and
/// <c>R' = FrontRight·(Center·M − Width·S) − Ambience·S_rear</c>, where <c>S_rear</c> is the side signal delayed by
/// <see cref="AmbienceDelayMs"/> and low-passed: the classic way to hear a pair of rear speakers from two. Headphones
/// then get crossfeed (or an HRTF) on top, so the sound sits outside the head instead of between the ears.
/// </para>
/// </summary>
public sealed record SpatialPlan(
    SurroundMode Mode,
    double FrontLeft,
    double FrontRight,
    double Center,
    double Width,
    double Ambience,
    double AmbienceDelayMs)
{
    /// <summary>Side gain at Spatial stereo 100 %.</summary>
    public const double MaxSpatialWidth = 1.8;

    /// <summary>Extra widening 3D surround adds on speakers at full intensity (multiplies Spatial stereo).</summary>
    public const double SpeakerWidenAtFullIntensity = 1.25;

    public const double SpeakerAmbienceDelayMs = 12;
    public const double HeadphoneAmbienceDelayMs = 18;
    public const double AmbienceLowPassHz = 5000;

    /// <summary>Below this a gain is treated as exactly 1 (or an ambience level as 0).</summary>
    private const double Epsilon = 0.0005;

    public bool Is3D => Mode is SurroundMode.Speakers or SurroundMode.Headphones;

    /// <summary>The 2x2 direct-sound matrix changes something (width, center or a front level).</summary>
    public bool HasMatrix =>
        Math.Abs(FrontLeft - 1) > Epsilon || Math.Abs(FrontRight - 1) > Epsilon ||
        Math.Abs(Center - 1) > Epsilon || Math.Abs(Width - 1) > Epsilon;

    public bool HasAmbience => Ambience > Epsilon;

    /// <summary>
    /// The largest a sample can get, relative to full scale in: |M| + |S| ≤ 1 for any input, so the direct part
    /// peaks at max(front)·max(center, width), and the rear part (an older sample) adds at most its own gain.
    /// </summary>
    public double PeakGain => Math.Max(FrontLeft, FrontRight) * Math.Max(Center, Width) + Ambience;

    /// <summary>Preamp trim (dB, ≤ 0) that keeps <see cref="PeakGain"/> from clipping.</summary>
    public double TrimDb => PeakGain > 1 + Epsilon ? -20.0 * Math.Log10(PeakGain) : 0.0;

    /// <param name="s">Surround settings with <see cref="SurroundMode.Auto"/> already resolved (unresolved Auto counts as 3D off).</param>
    public static SpatialPlan Create(SurroundSettings s)
    {
        static double Unit(double v) => double.IsFinite(v) ? Math.Clamp(v, 0, 1) : 0;
        static double Gain(double db) => double.IsFinite(db) ? Math.Pow(10, db / 20.0) : 1;

        double width = 1 + Unit(s.Width) * (MaxSpatialWidth - 1);
        var mode = s.Mode;
        bool is3D = mode is SurroundMode.Speakers or SurroundMode.Headphones;
        if (!is3D) return new SpatialPlan(mode, 1, 1, 1, width, 0, 0);

        var layout = (s.Layout ?? new VirtualSpeakerLayout()).Sanitized();
        double intensity = Unit(s.Amount);
        if (mode == SurroundMode.Speakers) width *= 1 + intensity * (SpeakerWidenAtFullIntensity - 1);

        return new SpatialPlan(
            mode,
            Gain(layout.FrontLeftDb),
            Gain(layout.FrontRightDb),
            Gain(layout.CenterDb),
            width,
            intensity * layout.SurroundLevel,
            mode == SurroundMode.Headphones ? HeadphoneAmbienceDelayMs : SpeakerAmbienceDelayMs);
    }

    /// <summary>
    /// The virtual subwoofer and tweeters as shelves (only while 3D surround is on). They are part of the EQ chain,
    /// so the response curve draws them and "Equalizer enabled" bypasses them with the rest of the tone controls.
    /// </summary>
    public static IEnumerable<FilterSpec> SpeakerFilters(SurroundSettings s)
    {
        if (s.Mode == SurroundMode.Off) yield break;
        var layout = (s.Layout ?? new VirtualSpeakerLayout()).Sanitized();
        string? header = "# 3D surround: virtual subwoofer and tweeters";

        if (Math.Abs(layout.SubwooferDb) > EqFilterPlan.MinToneDb)
        {
            yield return new FilterSpec("LSC", FilterShape.LowShelf, SubwooferFcHz, layout.SubwooferDb, SpeakerShelfQ, header);
            header = null;
        }
        if (Math.Abs(layout.TweeterDb) > EqFilterPlan.MinToneDb)
            yield return new FilterSpec("HSC", FilterShape.HighShelf, TweeterFcHz, layout.TweeterDb, SpeakerShelfQ, header);
    }

    public const double SubwooferFcHz = 80;
    public const double TweeterFcHz = 9000;
    public const double SpeakerShelfQ = 0.7;

    /// <summary>Worst-case boost the virtual subwoofer and tweeters add (both stack fully on the bands under them).</summary>
    public static double SpeakerBoostDb(SurroundSettings s) =>
        SpeakerFilters(s).Sum(f => Math.Max(0, f.GainDb ?? 0));
}
