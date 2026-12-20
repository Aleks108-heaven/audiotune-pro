using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Threading;
using AudioTunePro.App.Services;
using AudioTunePro.Core.Services;

namespace AudioTunePro.App.ViewModels;

/// <summary>
/// The Apps volume popup: one row per program with sound. The list is read only while the popup is open (every
/// <see cref="RefreshInterval"/>), on a background worker, and volume changes go out on another worker, so neither
/// the UI thread nor an idle app ever waits on the Windows audio service.
/// </summary>
public sealed class AppMixerViewModel : INotifyPropertyChanged, IDisposable
{
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(1.5);

    private readonly AppVolumeService _service = new();
    private readonly LatestWinsWorker<bool> _readWorker;
    private readonly LatestWinsWorker<bool> _writeWorker;
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<int, (float? volume, bool? muted)> _pending = new();
    private bool _isOpen;
    private bool _loaded;
    private volatile bool _disposed;

    public ObservableCollection<AppVolumeItem> Apps { get; } = new();

    public AppMixerViewModel()
    {
        _readWorker = new LatestWinsWorker<bool>(_ => Read(), "AppMixerRead");
        _writeWorker = new LatestWinsWorker<bool>(_ => Write(), "AppMixerWrite");
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = RefreshInterval };
        _timer.Tick += (_, _) => _readWorker.Submit(true);
    }

    public bool IsOpen
    {
        get => _isOpen;
        set
        {
            if (_isOpen == value) return;
            _isOpen = value;
            OnPropertyChanged();
            if (value)
            {
                _readWorker.Submit(true);
                _timer.Start();
            }
            else
            {
                _timer.Stop();
            }
        }
    }

    /// <summary>Shown instead of the list when nothing is playing.</summary>
    public bool IsEmpty => _loaded && Apps.Count == 0;

    private void Read()
    {
        var snapshot = _service.Snapshot();
        Post(() => Merge(snapshot));
    }

    /// <summary>Updates rows in place (a row being dragged is not yanked back), adds new programs, drops gone ones.</summary>
    private void Merge(IReadOnlyList<AppAudioSession> snapshot)
    {
        var keys = snapshot.Select(s => s.Key).ToHashSet();
        for (int i = Apps.Count - 1; i >= 0; i--)
            if (!keys.Contains(Apps[i].Key)) Apps.RemoveAt(i);

        for (int i = 0; i < snapshot.Count; i++)
        {
            var s = snapshot[i];
            var existing = Apps.FirstOrDefault(a => a.Key == s.Key);
            if (existing is null)
            {
                Apps.Insert(Math.Min(i, Apps.Count), new AppVolumeItem(this, s));
            }
            else
            {
                existing.Update(s);
            }
        }

        _loaded = true;
        OnPropertyChanged(nameof(IsEmpty));
    }

    internal void QueueVolume(int key, float volume)
    {
        lock (_pending) _pending[key] = (volume, _pending.TryGetValue(key, out var p) ? p.muted : null);
        _writeWorker.Submit(true);
    }

    internal void QueueMute(int key, bool muted)
    {
        lock (_pending) _pending[key] = (_pending.TryGetValue(key, out var p) ? p.volume : null, muted);
        _writeWorker.Submit(true);
    }

    private void Write()
    {
        KeyValuePair<int, (float? volume, bool? muted)>[] work;
        lock (_pending)
        {
            work = _pending.ToArray();
            _pending.Clear();
        }
        foreach (var (key, change) in work)
        {
            if (change.volume is { } v) _service.SetVolume(key, v);
            if (change.muted is { } m) _service.SetMute(key, m);
        }
    }

    private void Post(Action action)
    {
        if (_disposed) return;
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => { if (!_disposed) action(); });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _readWorker.Dispose();
        _writeWorker.Dispose();
        _service.Dispose();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>One row of the Apps volume popup.</summary>
public sealed class AppVolumeItem : INotifyPropertyChanged
{
    /// <summary>After the user moves a slider, refreshes leave it alone this long (the write may still be on its way).</summary>
    private static readonly TimeSpan UserHold = TimeSpan.FromSeconds(2);

    private readonly AppMixerViewModel _owner;
    private double _volume;
    private bool _muted;
    private DateTime _lastUserChange = DateTime.MinValue;

    internal AppVolumeItem(AppMixerViewModel owner, AppAudioSession session)
    {
        _owner = owner;
        Key = session.Key;
        Name = session.Name;
        Icon = session.Icon;
        _volume = Math.Round(session.Volume * 100);
        _muted = session.Muted;
    }

    public int Key { get; }
    public string Name { get; }
    public ImageSource? Icon { get; }
    public bool HasIcon => Icon is not null;

    /// <summary>0..100 %.</summary>
    public double Volume
    {
        get => _volume;
        set
        {
            value = Math.Round(Math.Clamp(double.IsFinite(value) ? value : 100, 0, 100));
            if (value == _volume) return;
            _volume = value;
            _lastUserChange = DateTime.UtcNow;
            OnPropertyChanged();
            _owner.QueueVolume(Key, (float)(value / 100));
        }
    }

    public bool IsMuted
    {
        get => _muted;
        set
        {
            if (value == _muted) return;
            _muted = value;
            _lastUserChange = DateTime.UtcNow;
            OnPropertyChanged();
            _owner.QueueMute(Key, value);
        }
    }

    internal void Update(AppAudioSession session)
    {
        if (DateTime.UtcNow - _lastUserChange < UserHold) return;
        var volume = Math.Round(session.Volume * 100);
        if (volume != _volume) { _volume = volume; OnPropertyChanged(nameof(Volume)); }
        if (session.Muted != _muted) { _muted = session.Muted; OnPropertyChanged(nameof(IsMuted)); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
