using System;
using System.Collections.Generic;
using System.IO;
using Avalonia.Threading;
using Windows.Foundation;
using Windows.Media.Control;

namespace u5shell;

public class MediaInfo
{
    public string AppId = "";
    public string Title = "";
    public string Artist = "";
    public bool Playing;
    public bool CanToggle;
    public bool CanPrevious;
    public bool CanNext;
    public GlobalSystemMediaTransportControlsSession Session;

    public void Toggle()
    {
        Run(Session.TryTogglePlayPauseAsync);
    }

    public void Previous()
    {
        Run(Session.TrySkipPreviousAsync);
    }

    public void Next()
    {
        Run(Session.TrySkipNextAsync);
    }

    // The player may have closed
    static async void Run(Func<IAsyncOperation<bool>> command)
    {
        try
        {
            await command();
        }
        catch (Exception e)
        {
            MediaHost.Instance.Report(e);
        }
    }
}

public class MediaHost
{
    public static MediaHost Instance = new MediaHost();

    public event Action Changed;
    public Action<string> Log;

    List<MediaInfo> sessions = new List<MediaInfo>();
    GlobalSystemMediaTransportControlsSessionManager manager;
    Dispatcher dispatcher;

    public async void Start()
    {
        if (dispatcher != null) return;
        dispatcher = Dispatcher.UIThread;
        try
        {
            manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            manager.SessionsChanged += delegate { Post(ReadSessions); };
            ReadSessions();
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    public void Report(Exception e)
    {
        if (Log != null) Log("media ERR " + e.Message);
    }

    // Media callbacks can arrive on worker threads
    void Post(Action action)
    {
        dispatcher.Post(delegate
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                Report(e);
            }
        }, DispatcherPriority.Normal);
    }

    void ReadSessions()
    {
        foreach (var m in sessions)
        {
            m.Session.PlaybackInfoChanged -= OnPlayback;
            m.Session.MediaPropertiesChanged -= OnProperties;
        }
        sessions.Clear();
        foreach (var s in manager.GetSessions())
        {
            var m = new MediaInfo();
            m.Session = s;
            m.AppId = s.SourceAppUserModelId;
            sessions.Add(m);
            s.PlaybackInfoChanged += OnPlayback;
            s.MediaPropertiesChanged += OnProperties;
            ReadPlayback(m);
            ReadProperties(m);
        }
        Raise();
    }

    void OnPlayback(GlobalSystemMediaTransportControlsSession session, PlaybackInfoChangedEventArgs e)
    {
        Post(delegate
        {
            foreach (var m in sessions)
                ReadPlayback(m);
            Raise();
        });
    }

    void OnProperties(GlobalSystemMediaTransportControlsSession session, MediaPropertiesChangedEventArgs e)
    {
        Post(delegate
        {
            foreach (var m in sessions)
                ReadProperties(m);
        });
    }

    void ReadPlayback(MediaInfo m)
    {
        var info = m.Session.GetPlaybackInfo();
        if (info == null) return;
        m.Playing = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        m.CanToggle = info.Controls.IsPlayPauseToggleEnabled || info.Controls.IsPlayEnabled || info.Controls.IsPauseEnabled;
        m.CanPrevious = info.Controls.IsPreviousEnabled;
        m.CanNext = info.Controls.IsNextEnabled;
    }

    async void ReadProperties(MediaInfo m)
    {
        try
        {
            var p = await m.Session.TryGetMediaPropertiesAsync();
            if (p == null) return;
            m.Title = p.Title;
            m.Artist = p.Artist;
            Raise();
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    void Raise()
    {
        if (Changed != null) Changed();
    }

    // Match by app ID or executable name. Prefer a playing session
    public MediaInfo Find(WindowInfo w)
    {
        MediaInfo best = null;
        foreach (var m in sessions)
            if (Matches(m.AppId, w) && (best == null || m.Playing && !best.Playing)) best = m;
        return best;
    }

    // Show controls on one window per app. Prefer a title containing the track name.
    public MediaInfo[] Assign(List<WindowInfo> windows)
    {
        var result = new MediaInfo[windows.Count];
        for (var i = 0; i < windows.Count; i++)
        {
            var m = Find(windows[i]);
            if (m == null) continue;
            var other = Array.IndexOf(result, m);
            if (other >= 0)
            {
                if (!Names(windows[i], m) || Names(windows[other], m)) continue;
                result[other] = null;
            }
            result[i] = m;
        }
        return result;
    }

    static bool Names(WindowInfo w, MediaInfo m)
    {
        return m.Title.Length > 0 && w.Title.Contains(m.Title);
    }

    static bool Matches(string id, WindowInfo w)
    {
        if (id.Length == 0) return false;
        foreach (var own in new string[] { w.ShellId, w.AppId, Path.GetFileName(w.Path), Path.GetFileNameWithoutExtension(w.Path) })
            if (string.Equals(id, own, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}