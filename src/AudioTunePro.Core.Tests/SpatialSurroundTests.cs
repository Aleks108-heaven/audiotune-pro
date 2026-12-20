using System.Text.Json;
using AudioTunePro.Core.Models;
using AudioTunePro.Core.Services;

namespace AudioTunePro.Core.Tests;

/// <summary>Spatial stereo, the 3D surround virtual-speaker room, and how both stay inside the limiter's budget.</summary>
public sealed class SpatialSurroundTests
{
    private static SurroundSettings Surround(SurroundMode mode, double amount = 0.5, double width = 0,
        Action<VirtualSpeakerLayout>? layout = null)
    {
        var s = new SurroundSettings { Mode = mode, Amount = amount, Width = width };
        layout?.Invoke(s.Layout);
        return s;
    }

    [Fact]
    public void Defaults_change_nothing_with_3D_off()
    {
        var plan = SpatialPlan.Create(Surround(SurroundMode.Off));

        Assert.False(plan.HasMatrix);
        Assert.False(plan.HasAmbience);
        Assert.Equal(0.0, plan.TrimDb);
        Assert.DoesNotContain("Copy:", EqualizerApoConfigGenerator.Generate(new EqEngine { Surround = Surround(SurroundMode.Off) }));
    }

    [Fact]
    public void Unresolved_Auto_counts_as_3D_off_but_keeps_spatial_stereo()
    {
        var plan = SpatialPlan.Create(Surround(SurroundMode.Auto, width: 0.5));

        Assert.False(plan.Is3D);
        Assert.False(plan.HasAmbience);
        Assert.Equal(1.4, plan.Width, 6);
    }

    [Fact]
    public void Rear_speaker_level_follows_intensity_times_the_layout_level()
    {
        var plan = SpatialPlan.Create(Surround(SurroundMode.Speakers, amount: 0.5, layout: l => l.SurroundLevel = 0.6));

        Assert.Equal(0.3, plan.Ambience, 6);
        Assert.Equal(SpatialPlan.SpeakerAmbienceDelayMs, plan.AmbienceDelayMs);
    }

    [Fact]
    public void Front_levels_and_center_reach_the_matrix()
    {
        var engine = new EqEngine
        {
            Surround = Surround(SurroundMode.Headphones, amount: 0, layout: l =>
            {
                l.FrontLeftDb = -6;
                l.CenterDb = 6;
            }),
        };
        var plan = SpatialPlan.Create(engine.Surround);
        var config = EqualizerApoConfigGenerator.Generate(engine);

        Assert.Equal(Math.Pow(10, -6 / 20.0), plan.FrontLeft, 6);
        Assert.Equal(1.0, plan.FrontRight, 6);
        Assert.Equal(Math.Pow(10, 6 / 20.0), plan.Center, 6);
        Assert.Contains("# Spatial stereo:", config);
        Assert.DoesNotContain("AUX2", config); // intensity 0: no rear speakers
    }

    /// <summary>Runs the written matrix on worst-case and random samples: nothing may exceed the plan's peak gain.</summary>
    [Theory]
    [InlineData(SurroundMode.Speakers, 1.0, 1.0, 0.0, 1.0)]
    [InlineData(SurroundMode.Speakers, 0.5, 0.3, 6.0, 0.6)]
    [InlineData(SurroundMode.Headphones, 1.0, 0.0, -3.0, 1.0)]
    [InlineData(SurroundMode.Off, 0.0, 1.0, 0.0, 0.0)]
    public void The_peak_gain_bounds_every_possible_output_sample(SurroundMode mode, double amount, double width,
        double centerDb, double rear)
    {
        var plan = SpatialPlan.Create(Surround(mode, amount, width, l => { l.CenterDb = centerDb; l.SurroundLevel = rear; }));
        double a = (plan.Center + plan.Width) / 2, b = (plan.Center - plan.Width) / 2;
        var random = new Random(7);
        double worst = 0;

        for (int i = 0; i < 20000; i++)
        {
            // Corners of the input square first (full-scale in phase / out of phase), then random samples.
            double l = i < 4 ? (i & 1) == 0 ? 1 : -1 : random.NextDouble() * 2 - 1;
            double r = i < 4 ? (i & 2) == 0 ? 1 : -1 : random.NextDouble() * 2 - 1;
            double lOld = random.NextDouble() * 2 - 1, rOld = random.NextDouble() * 2 - 1; // the delayed sample
            double rearSide = 0.5 * lOld - 0.5 * rOld;
            double outL = plan.FrontLeft * (a * l + b * r) + plan.Ambience * rearSide;
            double outR = plan.FrontRight * (a * r + b * l) - plan.Ambience * rearSide;
            worst = Math.Max(worst, Math.Max(Math.Abs(outL), Math.Abs(outR)));
        }

        Assert.True(worst <= plan.PeakGain + 1e-9, $"peak {worst} above the bound {plan.PeakGain}");
        Assert.True(worst * Math.Pow(10, plan.TrimDb / 20) <= 1 + 1e-9, "the trim does not keep it under full scale");
    }

    [Fact]
    public void Subwoofer_and_tweeters_are_shelves_drawn_on_the_curve_only_while_3D_is_on()
    {
        var on = new EqEngine { Surround = Surround(SurroundMode.Speakers, layout: l => { l.SubwooferDb = 6; l.TweeterDb = -3; }) };
        var off = new EqEngine { Surround = Surround(SurroundMode.Off, layout: l => { l.SubwooferDb = 6; l.TweeterDb = -3; }) };

        var plan = EqFilterPlan.Create(on);
        Assert.Contains(plan, f => f.Shape == FilterShape.LowShelf && f.FcHz == SpatialPlan.SubwooferFcHz && f.GainDb == 6);
        Assert.Contains(plan, f => f.Shape == FilterShape.HighShelf && f.FcHz == SpatialPlan.TweeterFcHz && f.GainDb == -3);
        Assert.Empty(EqFilterPlan.Create(off));

        Assert.True(FrequencyResponse.GainDb(on, 30) > FrequencyResponse.GainDb(off, 30) + 4);
        Assert.Contains("Filter 1: ON LSC Fc 80 Hz Gain 6.0 dB Q 0.7", EqualizerApoConfigGenerator.Generate(on));
    }

    [Fact]
    public void The_limiter_counts_a_subwoofer_boost_but_not_a_cut()
    {
        var flat = new EqEngine { Surround = Surround(SurroundMode.Speakers) };
        var boosted = new EqEngine { Surround = Surround(SurroundMode.Speakers, layout: l => { l.SubwooferDb = 6; l.TweeterDb = -4; }) };

        Assert.Equal(AutoGainLimiter.EstimatePeakBoostDb(flat) + 6, AutoGainLimiter.EstimatePeakBoostDb(boosted), 6);
    }

    [Fact]
    public void Layout_changes_count_as_modifications_and_survive_a_clone()
    {
        var a = new EqEngine();
        var b = a.Clone();
        b.Surround.Layout.TweeterDb = 2;
        Assert.False(a.IsEquivalentTo(b));
        Assert.Equal(2, b.Clone().Surround.Layout.TweeterDb);

        var c = a.Clone();
        c.Surround.Width = 0.4;
        Assert.False(a.IsEquivalentTo(c));
    }

    [Fact]
    public void Settings_saved_before_these_controls_existed_load_with_neutral_defaults()
    {
        const string json = """{ "Surround": { "Mode": 1, "Amount": 0.5, "HrtfFilePath": null } }""";

        var engine = JsonSerializer.Deserialize<EqEngine>(json)!.Sanitized();

        Assert.Equal(0, engine.Surround.Width);
        Assert.Equal(VirtualSpeakerLayout.DefaultSurroundLevel, engine.Surround.Layout.SurroundLevel);
        Assert.Equal(0, engine.Surround.Layout.SubwooferDb);
    }

    [Fact]
    public void Hand_edited_out_of_range_values_are_clamped()
    {
        var engine = new EqEngine
        {
            Surround = new SurroundSettings
            {
                Width = 7,
                Layout = new VirtualSpeakerLayout
                {
                    FrontLeftDb = 20, CenterDb = double.NaN, SurroundLevel = -1, SubwooferDb = 99, TweeterDb = -99,
                },
            },
        }.Sanitized();

        Assert.Equal(1, engine.Surround.Width);
        Assert.Equal(VirtualSpeakerLayout.MaxFrontDb, engine.Surround.Layout.FrontLeftDb);
        Assert.Equal(0, engine.Surround.Layout.CenterDb);
        Assert.Equal(0, engine.Surround.Layout.SurroundLevel);
        Assert.Equal(VirtualSpeakerLayout.MaxSubwooferDb, engine.Surround.Layout.SubwooferDb);
        Assert.Equal(VirtualSpeakerLayout.MinTweeterDb, engine.Surround.Layout.TweeterDb);
    }

    [Fact]
    public void A_null_layout_from_a_hand_edited_file_does_not_crash_anything()
    {
        var engine = new EqEngine { Surround = new SurroundSettings { Mode = SurroundMode.Speakers, Layout = null! } };

        Assert.NotNull(engine.Clone().Surround.Layout);
        Assert.NotNull(engine.Sanitized().Surround.Layout);
        Assert.Contains("AUX2", EqualizerApoConfigGenerator.Generate(engine));
    }
}
