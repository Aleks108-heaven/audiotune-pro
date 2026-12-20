using System.Globalization;
using System.Text.RegularExpressions;

namespace AudioTunePro.Core.Services;

/// <summary>What the rest of the user's Equalizer APO setup adds on top of AudioTune Pro's own include file.</summary>
/// <param name="PreampDb">Sum of every other <c>Preamp:</c> line.</param>
/// <param name="LoadsPlugins">A <c>VSTPlugin:</c> line loads third-party code into the audio service.</param>
/// <param name="FilterCount">Other active processing lines: enabled filters, <c>GraphicEQ</c>, <c>Convolution</c>, <c>Copy</c>, <c>Delay</c>.</param>
/// <param name="FilterBoostDb">Worst-case boost those filters can add (sum of their positive gains; an upper bound).</param>
/// <param name="ActiveLines">Active lines in config.txt itself other than AudioTune Pro's include: what turning the rest off would comment out.</param>
/// <param name="DisabledLines">Lines of config.txt that AudioTune Pro has turned off and can turn back on.</param>
public sealed record ExternalConfigInfo(
    double PreampDb,
    bool LoadsPlugins,
    int FilterCount = 0,
    double FilterBoostDb = 0,
    int ActiveLines = 0,
    int DisabledLines = 0)
{
    public static readonly ExternalConfigInfo None = new(0, false);

    /// <summary>Gain the rest of the config can stack on ours in the worst case: what the limiter must count.</summary>
    public double StackedGainDb => PreampDb + FilterBoostDb;

    /// <summary>The rest of the config changes the sound (level, curve or plugins), not just selects devices or channels.</summary>
    public bool ChangesSound => Math.Abs(PreampDb) >= 0.05 || LoadsPlugins || FilterCount > 0;

    /// <summary>There is something in config.txt that <see cref="ApoConfigWriter.DisableOtherLines"/> would turn off.</summary>
    public bool CanDisable => ChangesSound && ActiveLines > 0;
}

/// <summary>
/// Reads the user's own Equalizer APO configuration (config.txt and the files it includes from the same
/// folder, never AudioTune Pro's include file) for what AudioTune Pro cannot otherwise see: extra
/// <c>Preamp:</c> gain and filters (such as the bass boost in Equalizer APO's own <c>example.txt</c>), which
/// stack on top of ours and defeat the clipping limiter, and <c>VSTPlugin:</c> lines, which load third-party
/// code into the Windows audio service.
/// This is an estimate: it adds up every Preamp line and every positive filter gain, and ignores Device:/Channel: conditions.
/// </summary>
public static class ExternalApoConfig
{
    private const long MaxFileBytes = 1024 * 1024;
    private const int MaxFiles = 16;
    private const int MaxIncludeDepth = 3;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Number = @"[+-]?\d+(?:[.,]\d+)?";

    private static readonly Regex PreampLine = new($@"^\s*Preamp\s*:\s*(?<v>{Number})", Options, RegexTimeout);
    private static readonly Regex PluginLine = new(@"^\s*VSTPlugin\s*:", Options, RegexTimeout);
    private static readonly Regex IncludeLine = new(@"^\s*Include\s*:\s*(?<f>.+?)\s*$", Options, RegexTimeout);
    // "Filter 1: ON PK Fc 20 Hz Gain 4 dB Q 1" (Room EQ Wizard style, decimal comma allowed); "OFF" filters do nothing.
    private static readonly Regex FilterLine = new(@"^\s*Filter\s*\d*\s*:\s*(?<state>ON|OFF)\b", Options, RegexTimeout);
    private static readonly Regex GainField = new($@"\bGain\s+(?<g>{Number})\s*dB", Options, RegexTimeout);
    private static readonly Regex GraphicEqLine = new(@"^\s*GraphicEQ\s*:(?<pts>.*)$", Options, RegexTimeout);
    private static readonly Regex OtherProcessingLine = new(@"^\s*(Convolution|Copy|Delay)\s*:", Options, RegexTimeout);

    public static ExternalConfigInfo Scan(string mainConfigPath)
    {
        double preamp = 0, boost = 0;
        bool plugins = false;
        int filters = 0, activeLines = 0, disabledLines = 0;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string directory;
        try { directory = Path.GetDirectoryName(Path.GetFullPath(mainConfigPath)) ?? string.Empty; }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return ExternalConfigInfo.None;
        }

        void Visit(string path, int depth)
        {
            if (visited.Count >= MaxFiles || !visited.Add(path)) return;
            if (string.Equals(Path.GetFileName(path), ApoConfigWriter.IncludeFileName, StringComparison.OrdinalIgnoreCase)) return;

            string[] lines;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length > MaxFileBytes) return;
                lines = File.ReadAllLines(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }

            foreach (var raw in lines)
            {
                var line = raw.TrimStart();
                if (depth == 0 && ApoConfigWriter.IsDisabledLine(line)) { disabledLines++; continue; }
                if (line.Length == 0 || line[0] == '#') continue;
                if (depth == 0 && !ApoConfigWriter.IsOwnIncludeLine(line)) activeLines++;

                try
                {
                    var m = PreampLine.Match(line);
                    if (m.Success)
                    {
                        if (TryParse(m.Groups["v"].Value, out var db)) preamp += db;
                        continue;
                    }

                    if (PluginLine.IsMatch(line)) { plugins = true; continue; }

                    var filter = FilterLine.Match(line);
                    if (filter.Success)
                    {
                        if (!filter.Groups["state"].Value.Equals("ON", StringComparison.OrdinalIgnoreCase)) continue;
                        filters++;
                        var gain = GainField.Match(line);
                        if (gain.Success && TryParse(gain.Groups["g"].Value, out var g) && g > 0) boost += g;
                        continue;
                    }

                    var graphic = GraphicEqLine.Match(line);
                    if (graphic.Success)
                    {
                        filters++;
                        boost += Math.Max(0, MaxGraphicEqGain(graphic.Groups["pts"].Value));
                        continue;
                    }

                    if (OtherProcessingLine.IsMatch(line)) { filters++; continue; }

                    var inc = IncludeLine.Match(line);
                    if (inc.Success && depth < MaxIncludeDepth)
                    {
                        // Only plain file names next to config.txt are followed: never a path the app would then read blindly.
                        var name = inc.Groups["f"].Value.Trim('"');
                        if (name.Length > 0 && name == Path.GetFileName(name) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
                            Visit(Path.Combine(directory, name), depth + 1);
                    }
                }
                catch (RegexMatchTimeoutException)
                {
                    // A pathological line is skipped rather than allowed to stall the scan.
                }
            }
        }

        Visit(Path.GetFullPath(mainConfigPath), 0);
        var result = new ExternalConfigInfo(preamp, plugins, filters, boost, activeLines, disabledLines);
        return result == ExternalConfigInfo.None ? ExternalConfigInfo.None : result;
    }

    /// <summary>Highest gain among a GraphicEQ line's "frequency gain; frequency gain" points.</summary>
    private static double MaxGraphicEqGain(string points)
    {
        double max = 0;
        foreach (var point in points.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = point.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && TryParse(parts[1], out var gain)) max = Math.Max(max, gain);
        }
        return max;
    }

    private static bool TryParse(string text, out double value) =>
        double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
        double.IsFinite(value);
}
