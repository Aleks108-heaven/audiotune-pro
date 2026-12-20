using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AudioTunePro.Core.Services;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using System.Runtime.InteropServices;

namespace AudioTunePro.App.Services;

/// <summary>One program that has sound on the default playback device (all its audio sessions together).</summary>
/// <param name="Key">The process id, or 0 for Windows' system sounds.</param>
/// <param name="Icon">The program's icon, frozen so it can cross threads; null when it cannot be read.</param>
public sealed record AppAudioSession(int Key, string Name, float Volume, bool Muted, ImageSource? Icon);

/// <summary>
/// Per-app volume through the Windows mixer (the same audio-session volumes the Volume Mixer shows), on the
/// default playback device. Nothing here goes through Equalizer APO, and nothing is injected into other programs:
/// each program's volume is a documented Windows setting that Windows itself keeps.
/// Every member can block on the Windows audio service, so call them from a background thread, never the UI thread.
/// </summary>
public sealed class AppVolumeService : IDisposable
{
    private readonly object _gate = new();
    // Created on first use, on a worker thread (MTA): made on the UI thread it would route every call through it.
    private MMDeviceEnumerator? _enumerator;
    private readonly Dictionary<int, string> _names = new();
    private readonly Dictionary<int, ImageSource?> _icons = new();
    private readonly int _ownProcessId = Environment.ProcessId;
    private bool _disposed;

    /// <summary>The programs that currently have an audio session, sorted by name (system sounds last).</summary>
    public IReadOnlyList<AppAudioSession> Snapshot()
    {
        var groups = new Dictionary<int, (float volume, bool muted, int count)>();
        lock (_gate)
        {
            if (_disposed) return Array.Empty<AppAudioSession>();
            ForEachSession((key, session) =>
            {
                var simple = session.SimpleAudioVolume;
                float volume = simple.Volume;
                bool muted = simple.Mute;
                groups[key] = groups.TryGetValue(key, out var g)
                    ? (Math.Max(g.volume, volume), g.muted && muted, g.count + 1)
                    : (volume, muted, 1);
                if (key != 0 && !_names.ContainsKey(key)) _names[key] = NameOf(key, session.DisplayName);
                return false;
            });

            // Process ids are reused: forget names and icons of programs that are gone.
            foreach (var gone in _names.Keys.Where(k => !groups.ContainsKey(k)).ToList())
            {
                _names.Remove(gone);
                _icons.Remove(gone);
            }

            return groups
                .Select(g => new AppAudioSession(g.Key, g.Key == 0 ? "System sounds" : _names[g.Key], g.Value.volume,
                    g.Value.muted, IconOf(g.Key)))
                .OrderBy(s => s.Key == 0 ? 1 : 0).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
    }

    /// <summary>Sets the volume (0..1) of every session the program has.</summary>
    public void SetVolume(int key, float volume)
    {
        volume = Math.Clamp(float.IsFinite(volume) ? volume : 1f, 0f, 1f);
        lock (_gate)
        {
            if (_disposed) return;
            ForEachSession((k, session) =>
            {
                if (k == key) session.SimpleAudioVolume.Volume = volume;
                return false;
            });
        }
    }

    public void SetMute(int key, bool muted)
    {
        lock (_gate)
        {
            if (_disposed) return;
            ForEachSession((k, session) =>
            {
                if (k == key) session.SimpleAudioVolume.Mute = muted;
                return false;
            });
        }
    }

    /// <summary>Visits the live sessions of the default playback device; each is disposed after the visit.</summary>
    private void ForEachSession(Func<int, AudioSessionControl, bool> visit)
    {
        try
        {
            _enumerator ??= new MMDeviceEnumerator();
            using var device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var manager = device.AudioSessionManager;
            manager.RefreshSessions();
            var sessions = manager.Sessions;
            for (int i = 0; i < sessions.Count; i++)
            {
                using var session = sessions[i];
                if (session.State == AudioSessionState.AudioSessionStateExpired) continue;
                int key = session.IsSystemSoundsSession ? 0 : (int)session.GetProcessID;
                if (key == _ownProcessId) continue;
                if (visit(key, session)) break;
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidCastException or ArgumentException)
        {
            // No playback device, or Windows' audio service restarting: there is simply nothing to show this time.
            AppLog.Warn("Could not read the per-app volumes", ex);
        }
    }

    /// <summary>The program's own description ("Google Chrome"), else its process name; never anything it asked for itself.</summary>
    private static string NameOf(int processId, string sessionDisplayName)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            var path = ImagePath(processId);
            if (path is not null)
            {
                var description = FileVersionInfo.GetVersionInfo(path).FileDescription;
                if (!string.IsNullOrWhiteSpace(description)) return Clean(description);
            }
            // A plain display name is fine; one that points into a resource DLL ("@%SystemRoot%\...") is not readable.
            if (!string.IsNullOrWhiteSpace(sessionDisplayName) && !sessionDisplayName.StartsWith('@'))
                return Clean(sessionDisplayName);
            return Clean(process.ProcessName);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception
                                       or IOException or UnauthorizedAccessException)
        {
            return $"Process {processId}";
        }
    }

    private static string Clean(string text)
    {
        var line = new string(text.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return line.Length > 60 ? line[..60] : line;
    }

    /// <summary>
    /// The program's .exe path, asked for with the least access Windows has (PROCESS_QUERY_LIMITED_INFORMATION), the
    /// same right Task Manager uses. Process.MainModule would instead open the process for reading its memory, which
    /// fails on many programs and is the kind of access antivirus heuristics watch for.
    /// </summary>
    private static string? ImagePath(int processId)
    {
        const uint ProcessQueryLimitedInformation = 0x1000;
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, (uint)processId);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var buffer = new char[1024];
            uint size = (uint)buffer.Length;
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? new string(buffer, 0, (int)size) : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, [Out] char[] exeName, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    private ImageSource? IconOf(int key)
    {
        if (key == 0) return null;
        if (_icons.TryGetValue(key, out var cached)) return cached;

        ImageSource? icon = null;
        try
        {
            if (ImagePath(key) is { } path)
            {
                using var extracted = System.Drawing.Icon.ExtractAssociatedIcon(path);
                if (extracted is not null)
                {
                    var source = Imaging.CreateBitmapSourceFromHIcon(extracted.Handle, Int32Rect.Empty,
                        BitmapSizeOptions.FromWidthAndHeight(20, 20));
                    source.Freeze();
                    icon = source;
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception
                                       or IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            // No icon: the row shows the name alone.
        }
        _icons[key] = icon;
        return icon;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _enumerator?.Dispose();
        }
    }
}
