namespace AudioTunePro.Core.Services;

/// <summary>
/// The file side of driving Equalizer APO: writes AudioTune Pro's own include file and makes sure the
/// user's config.txt references it exactly once. The rest of config.txt is only changed when the user asks
/// (<see cref="DisableOtherLines"/>), and then reversibly. Kept free of registry/UI code so it can be tested
/// against a temp directory.
/// </summary>
public static class ApoConfigWriter
{
    public const string IncludeFileName = "AudioTunePro.txt";
    public const string BackupFileName = "config.txt.audiotunepro-backup";
    private const string IncludeLine = "Include: " + IncludeFileName;

    /// <summary>Marks a line of config.txt that AudioTune Pro turned off; <see cref="RestoreOtherLines"/> removes it again.</summary>
    public const string DisabledPrefix = "# Disabled by AudioTune Pro: ";

    // Equalizer APO's service (and antivirus scanners) can hold a config file open for a moment while it reloads,
    // which makes a replace fail with "Access to the path is denied"; a short retry rides that out.
    private const int ReplaceAttempts = 5;
    private static readonly TimeSpan ReplaceBackoff = TimeSpan.FromMilliseconds(60);

    // Every read-modify-write of config.txt goes through this, so an apply and a disable never interleave.
    private static readonly Lock MainConfigLock = new();

    /// <summary>Writes the snippet (write-then-replace, so APO's hot-reload never sees a half file) and ensures the include line.</summary>
    public static void Apply(string configDirectory, string renderedConfig)
    {
        Directory.CreateDirectory(configDirectory);
        WriteAtomically(Path.Combine(configDirectory, IncludeFileName), renderedConfig);
        EnsureIncludeLine(Path.Combine(configDirectory, "config.txt"));
    }

    public static void EnsureIncludeLine(string mainConfigPath)
    {
        lock (MainConfigLock)
        {
            if (!File.Exists(mainConfigPath))
            {
                File.WriteAllText(mainConfigPath, IncludeLine + Environment.NewLine);
                return;
            }

            var text = File.ReadAllText(mainConfigPath);
            if (text.Split('\n').Any(l => IsOwnIncludeLine(l.Trim()))) return;

            // Start on a fresh line even if the file doesn't end with one.
            var lead = text.Length == 0 || text.EndsWith('\n') ? string.Empty : Environment.NewLine;
            File.AppendAllText(mainConfigPath,
                lead + "# Added by AudioTune Pro:" + Environment.NewLine + IncludeLine + Environment.NewLine);
        }
    }

    /// <summary>
    /// Turns off everything else in config.txt (other Preamp lines, includes such as Equalizer APO's own
    /// <c>example.txt</c>, filters, plugins, device conditions) by commenting it out with <see cref="DisabledPrefix"/>,
    /// so that only AudioTune Pro's include is heard. Nothing is deleted: a copy of the file is saved as
    /// <see cref="BackupFileName"/> first and <see cref="RestoreOtherLines"/> puts every line back.
    /// </summary>
    /// <returns>How many lines were turned off.</returns>
    public static int DisableOtherLines(string mainConfigPath)
    {
        lock (MainConfigLock)
        {
            if (!File.Exists(mainConfigPath)) return 0;

            var original = File.ReadAllText(mainConfigPath);
            var lines = SplitLines(original);
            int changed = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                var trimmed = lines[i].Trim();
                if (trimmed.Length == 0 || trimmed[0] == '#' || IsOwnIncludeLine(trimmed)) continue;
                lines[i] = DisabledPrefix + lines[i];
                changed++;
            }
            if (changed == 0) return 0;

            var directory = Path.GetDirectoryName(Path.GetFullPath(mainConfigPath)) ?? string.Empty;
            WriteAtomically(Path.Combine(directory, BackupFileName), original);
            WriteAtomically(mainConfigPath, JoinLines(lines, original));
            return changed;
        }
    }

    /// <summary>Turns back on every line <see cref="DisableOtherLines"/> turned off. Returns how many.</summary>
    public static int RestoreOtherLines(string mainConfigPath)
    {
        lock (MainConfigLock)
        {
            if (!File.Exists(mainConfigPath)) return 0;

            var original = File.ReadAllText(mainConfigPath);
            var lines = SplitLines(original);
            int changed = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                var start = lines[i].Length - lines[i].TrimStart().Length;
                if (!IsDisabledLine(lines[i].TrimStart())) continue;
                lines[i] = lines[i][(start + DisabledPrefix.Length)..];
                changed++;
            }
            if (changed > 0) WriteAtomically(mainConfigPath, JoinLines(lines, original));
            return changed;
        }
    }

    /// <summary>The line (already trimmed) is AudioTune Pro's own include.</summary>
    public static bool IsOwnIncludeLine(string trimmedLine) =>
        trimmedLine.Equals(IncludeLine, StringComparison.OrdinalIgnoreCase);

    /// <summary>The line (already trimmed at the start) was turned off by <see cref="DisableOtherLines"/>.</summary>
    public static bool IsDisabledLine(string trimmedLine) =>
        trimmedLine.StartsWith(DisabledPrefix, StringComparison.Ordinal);

    private static string[] SplitLines(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        // A trailing newline leaves one empty element; JoinLines puts the newline back.
        return text.EndsWith('\n') ? lines[..^1] : lines;
    }

    private static string JoinLines(string[] lines, string original)
    {
        var newline = original.Contains("\r\n") || !original.Contains('\n') ? "\r\n" : "\n";
        return string.Join(newline, lines) + (original.EndsWith('\n') ? newline : string.Empty);
    }

    private static void WriteAtomically(string path, string contents)
    {
        var tempPath = path + ".tmp";
        File.WriteAllText(tempPath, contents);
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(tempPath, path, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < ReplaceAttempts)
            {
                Thread.Sleep(ReplaceBackoff * attempt);
            }
            catch
            {
                TryDelete(tempPath);
                throw;
            }
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
