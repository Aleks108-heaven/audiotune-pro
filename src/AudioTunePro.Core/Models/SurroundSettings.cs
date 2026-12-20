namespace AudioTunePro.Core.Models;

public enum SurroundMode
{
    Off = 0,

    /// <summary>Stereo widening for laptop/desk speakers (mid/side matrix, gain math only).</summary>
    Speakers = 1,

    /// <summary>Headphone 3D: crossfeed by default, or HRTF convolution if an impulse-response file is set.</summary>
    Headphones = 2,

    /// <summary>Picks Speakers or Headphones from the current output device. Resolved by the app before rendering.</summary>
    Auto = 3,
}

public enum OutputKind
{
    Speakers,
    Headphones,
}

/// <summary>
/// 3D surround settings. Both modes are chosen to be as cheap as Equalizer APO allows:
/// Speakers is a 2x2 gain matrix (a handful of multiplies per sample), and Headphones
/// crossfeed is two low-pass biquads plus a sub-millisecond delay. Only the optional
/// HRTF path uses FFT convolution, which costs noticeably more.
/// </summary>
public sealed class SurroundSettings
{
    public SurroundMode Mode { get; set; } = SurroundMode.Auto;

    /// <summary>Effect strength from 0 (none) to 1 (maximum).</summary>
    public double Amount { get; set; } = 0.5;

    /// <summary>
    /// Optional HRTF/binaural impulse-response WAV for Headphones mode. A 2-channel file is
    /// convolved per ear; a 4-channel file is treated by Equalizer APO as a true-stereo IR.
    /// Keep it short (256-512 samples) to keep CPU use low.
    /// </summary>
    public string? HrtfFilePath { get; set; }

    /// <summary>
    /// The only kind of path allowed into the Equalizer APO config: the config is read by Windows'
    /// audio service (audiodg.exe), so a path must be a plain, fully-qualified local .wav file.
    /// Rejected: control characters (CR/LF would start a new config line), UNC/device paths
    /// (would make the audio service open network or device paths), relative paths (resolved
    /// against the service's own directory), NTFS alternate streams, wildcards and non-.wav files.
    /// </summary>
    public static bool IsSafeHrtfPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var p = path.Trim();

        if (p.Length > 259) return false;
        if (p.Any(char.IsControl)) return false;
        if (p.IndexOfAny(new[] { '"', '<', '>', '|', '*', '?' }) >= 0) return false;
        if (p.StartsWith(@"\\", StringComparison.Ordinal) || p.StartsWith("//", StringComparison.Ordinal)) return false;
        if (p.IndexOf(':', 2 <= p.Length ? 2 : 0) >= 0) return false; // only the drive-letter colon
        if (!Path.IsPathFullyQualified(p)) return false;
        return p.EndsWith(".wav", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Spatial stereo: how much wider than the recording the stereo image is made, from 0 (as recorded) to 1
    /// (side signal x1.8). Independent of <see cref="Mode"/>: it works with 3D surround off too.
    /// </summary>
    public double Width { get; set; }

    /// <summary>Levels of the virtual speakers 3D surround places around the listener; unused while 3D is off.</summary>
    public VirtualSpeakerLayout Layout { get; set; } = new();

    public SurroundSettings Clone() => new()
    {
        Mode = Mode,
        Amount = Amount,
        HrtfFilePath = HrtfFilePath,
        Width = Width,
        Layout = (Layout ?? new VirtualSpeakerLayout()).Clone(),
    };
}

/// <summary>
/// The virtual room 3D surround builds from a stereo signal. Front left/right and center are levels of the
/// direct sound, the surround pair is a delayed, softened copy of the side signal heard as rear speakers, and the
/// subwoofer and tweeters are low and high shelves (they are drawn on the response curve like any other filter).
/// </summary>
public sealed class VirtualSpeakerLayout
{
    public const double MinFrontDb = -12, MaxFrontDb = 0;
    public const double MinCenterDb = -12, MaxCenterDb = 6;
    public const double MinSubwooferDb = -12, MaxSubwooferDb = 9;
    public const double MinTweeterDb = -9, MaxTweeterDb = 9;
    public const double DefaultSurroundLevel = 0.6;

    public double FrontLeftDb { get; set; }
    public double FrontRightDb { get; set; }

    /// <summary>Level of what both channels share (voices, solo instruments) against the rest.</summary>
    public double CenterDb { get; set; }

    /// <summary>Rear (surround) speaker level, 0 (off) to 1; scaled by the 3D intensity.</summary>
    public double SurroundLevel { get; set; } = DefaultSurroundLevel;

    public double SubwooferDb { get; set; }
    public double TweeterDb { get; set; }

    public VirtualSpeakerLayout Clone() => (VirtualSpeakerLayout)MemberwiseClone();

    public VirtualSpeakerLayout Sanitized()
    {
        static double Fix(double v, double min, double max, double fallback = 0) =>
            double.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;

        return new VirtualSpeakerLayout
        {
            FrontLeftDb = Fix(FrontLeftDb, MinFrontDb, MaxFrontDb),
            FrontRightDb = Fix(FrontRightDb, MinFrontDb, MaxFrontDb),
            CenterDb = Fix(CenterDb, MinCenterDb, MaxCenterDb),
            SurroundLevel = Fix(SurroundLevel, 0, 1, DefaultSurroundLevel),
            SubwooferDb = Fix(SubwooferDb, MinSubwooferDb, MaxSubwooferDb),
            TweeterDb = Fix(TweeterDb, MinTweeterDb, MaxTweeterDb),
        };
    }

    public bool IsEquivalentTo(VirtualSpeakerLayout other) =>
        Math.Abs(FrontLeftDb - other.FrontLeftDb) <= 0.001 &&
        Math.Abs(FrontRightDb - other.FrontRightDb) <= 0.001 &&
        Math.Abs(CenterDb - other.CenterDb) <= 0.001 &&
        Math.Abs(SurroundLevel - other.SurroundLevel) <= 0.001 &&
        Math.Abs(SubwooferDb - other.SubwooferDb) <= 0.001 &&
        Math.Abs(TweeterDb - other.TweeterDb) <= 0.001;
}
