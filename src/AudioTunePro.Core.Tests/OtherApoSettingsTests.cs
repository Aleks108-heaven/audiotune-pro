using AudioTunePro.Core.Models;
using AudioTunePro.Core.Services;

namespace AudioTunePro.Core.Tests;

/// <summary>
/// The rest of Equalizer APO's config.txt playing on top of AudioTune Pro: the stock setup's
/// <c>Include: example.txt</c> bass boost, another Preamp, and turning them off and back on.
/// </summary>
public sealed class OtherApoSettingsTests : IDisposable
{
    // Equalizer APO's own example.txt (Room EQ Wizard export): +4 dB at 20 Hz, +2 dB at 45 Hz, the rest OFF.
    private const string ExampleTxt =
        "Filter Settings file\r\n\r\nRoom EQ V5,01\r\nNotes:Simple bass boost\r\n\r\nEqualiser: Generic\r\n" +
        "Filter  1: ON  PK       Fc    20,0 Hz  Gain   4,0 dB  Q  1,00\r\n" +
        "Filter  2: ON  PK       Fc    45,0 Hz  Gain   2,0 dB  Q  1,00\r\n" +
        "Filter  3: OFF None   \r\n" +
        "Filter  4: OFF None   \r\n";

    private const string UserConfig =
        "Preamp: 7 dB\r\n" +
        "Include: example.txt\r\n" +
        "# GraphicEQ: 25 0; 40 0; 63 2.7\r\n" +
        "# Added by AudioTune Pro:\r\n" +
        "Include: AudioTunePro.txt\r\n";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "atp-other-" + Guid.NewGuid().ToString("N"));

    public OtherApoSettingsTests()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "example.txt"), ExampleTxt);
        File.WriteAllText(Path.Combine(_dir, "AudioTunePro.txt"), "Preamp: -20 dB\r\nFilter 1: ON PK Fc 100 Hz Gain 9 dB Q 1\r\n");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string MainConfig => Path.Combine(_dir, "config.txt");

    [Fact]
    public void The_stock_example_bass_boost_is_seen_as_filters_and_counted_as_gain()
    {
        File.WriteAllText(MainConfig, UserConfig);

        var info = ExternalApoConfig.Scan(MainConfig);

        Assert.Equal(7.0, info.PreampDb, 3);
        Assert.Equal(2, info.FilterCount);           // the OFF filters do nothing
        Assert.Equal(6.0, info.FilterBoostDb, 3);    // 4 + 2, decimal commas read correctly
        Assert.Equal(13.0, info.StackedGainDb, 3);
        Assert.Equal(2, info.ActiveLines);           // Preamp + Include: example.txt; ours and comments are not counted
        Assert.True(info.ChangesSound);
        Assert.True(info.CanDisable);
    }

    [Fact]
    public void GraphicEQ_counts_its_highest_point_and_cuts_add_nothing()
    {
        File.WriteAllText(MainConfig,
            "GraphicEQ: 25 -3; 100 2.5; 1000 0\r\nFilter: ON PK Fc 300 Hz Gain -4 dB Q 1\r\nCopy: L=R\r\n");

        var info = ExternalApoConfig.Scan(MainConfig);

        Assert.Equal(3, info.FilterCount);
        Assert.Equal(2.5, info.FilterBoostDb, 3);
    }

    [Fact]
    public void Device_selectors_alone_do_not_change_the_sound()
    {
        File.WriteAllText(MainConfig, "Device: Speakers\r\nInclude: AudioTunePro.txt\r\n");

        var info = ExternalApoConfig.Scan(MainConfig);

        Assert.False(info.ChangesSound);
        Assert.False(info.CanDisable);
    }

    [Fact]
    public void The_limiter_trims_for_the_example_bass_boost_too()
    {
        File.WriteAllText(MainConfig, UserConfig);
        var info = ExternalApoConfig.Scan(MainConfig);
        var engine = EqEngine.Create(10);
        engine.Limiter.AutoGainProtection = true;
        engine.Limiter.CeilingDb = 0;

        Assert.Equal(-13.0, AutoGainLimiter.ComputeTrimDb(engine, info.StackedGainDb), 3);
    }

    [Fact]
    public void Turning_the_rest_off_leaves_only_our_include_active_and_keeps_a_backup()
    {
        File.WriteAllText(MainConfig, UserConfig);

        var changed = ApoConfigWriter.DisableOtherLines(MainConfig);

        Assert.Equal(2, changed);
        Assert.Equal(new[]
        {
            "# Disabled by AudioTune Pro: Preamp: 7 dB",
            "# Disabled by AudioTune Pro: Include: example.txt",
            "# GraphicEQ: 25 0; 40 0; 63 2.7",
            "# Added by AudioTune Pro:",
            "Include: AudioTunePro.txt",
        }, File.ReadAllLines(MainConfig));
        Assert.Equal(UserConfig, File.ReadAllText(Path.Combine(_dir, ApoConfigWriter.BackupFileName)));

        var info = ExternalApoConfig.Scan(MainConfig);
        Assert.False(info.ChangesSound);
        Assert.False(info.CanDisable);
        Assert.Equal(2, info.DisabledLines);
        Assert.Equal(0, info.StackedGainDb, 3);
    }

    [Fact]
    public void Turning_back_on_restores_the_file_byte_for_byte()
    {
        File.WriteAllText(MainConfig, UserConfig);
        ApoConfigWriter.DisableOtherLines(MainConfig);

        var restored = ApoConfigWriter.RestoreOtherLines(MainConfig);

        Assert.Equal(2, restored);
        Assert.Equal(UserConfig, File.ReadAllText(MainConfig));
        Assert.Equal(0, ExternalApoConfig.Scan(MainConfig).DisabledLines);
    }

    [Fact]
    public void Indentation_and_LF_line_endings_survive_a_round_trip()
    {
        const string text = "  Preamp: -6 dB\nInclude: example.txt\nInclude: AudioTunePro.txt";
        File.WriteAllText(MainConfig, text);

        ApoConfigWriter.DisableOtherLines(MainConfig);
        Assert.DoesNotContain("\r\n", File.ReadAllText(MainConfig));
        ApoConfigWriter.RestoreOtherLines(MainConfig);

        Assert.Equal(text, File.ReadAllText(MainConfig));
    }

    [Fact]
    public void Nothing_to_turn_off_writes_nothing()
    {
        const string text = "# just a comment\r\nInclude: AudioTunePro.txt\r\n";
        File.WriteAllText(MainConfig, text);

        Assert.Equal(0, ApoConfigWriter.DisableOtherLines(MainConfig));
        Assert.Equal(0, ApoConfigWriter.RestoreOtherLines(MainConfig));
        Assert.Equal(text, File.ReadAllText(MainConfig));
        Assert.False(File.Exists(Path.Combine(_dir, ApoConfigWriter.BackupFileName)));
    }

    [Fact]
    public void Turning_off_twice_does_not_double_the_marker()
    {
        File.WriteAllText(MainConfig, UserConfig);

        ApoConfigWriter.DisableOtherLines(MainConfig);
        Assert.Equal(0, ApoConfigWriter.DisableOtherLines(MainConfig));
        ApoConfigWriter.RestoreOtherLines(MainConfig);

        Assert.Equal(UserConfig, File.ReadAllText(MainConfig));
    }

    [Fact]
    public void A_missing_config_is_left_alone()
    {
        Assert.Equal(0, ApoConfigWriter.DisableOtherLines(MainConfig));
        Assert.Equal(0, ApoConfigWriter.RestoreOtherLines(MainConfig));
        Assert.False(File.Exists(MainConfig));
    }

    [Fact]
    public void Apply_leaves_no_temp_file_behind()
    {
        ApoConfigWriter.Apply(_dir, "Preamp: 0 dB\r\n");

        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }
}
