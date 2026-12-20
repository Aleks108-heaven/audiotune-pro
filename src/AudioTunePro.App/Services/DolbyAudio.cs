using System.IO;
using System.Diagnostics;
using AudioTunePro.Core.Services;
using Microsoft.Win32;

namespace AudioTunePro.App.Services;

/// <summary>
/// Dolby's audio processing (Dolby Atmos / Dolby Audio, "DAX"), which PC makers install with their audio driver.
/// Dolby publishes no API for other programs, so AudioTune Pro only detects it and opens Dolby's own app; it never
/// talks to Dolby's service or changes its settings.
/// </summary>
internal static class DolbyAudio
{
    private const string ServiceKey = @"SYSTEM\CurrentControlSet\Services\DolbyDAXAPI";

    /// <summary>Registered by the Dolby Access app (see its AppxManifest).</summary>
    private const string AppUri = "dl-dolbyaccess:";

    /// <summary>Reads one registry key (no admin rights needed); false on any error.</summary>
    public static bool IsInstalled()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(ServiceKey);
            return key is not null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    public static bool TryOpenApp()
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(AppUri) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            AppLog.Warn("Could not open Dolby Access", ex);
            return false;
        }
    }
}
