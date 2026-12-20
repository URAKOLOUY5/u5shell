using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using Windows.ApplicationModel;
using Windows.Storage.Streams;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace u5shell;

public class ListenerService
{
    public event Action<NotificationItem> Received;
    public event Action<string> Status;

    Dictionary<string, IImage> logos = new Dictionary<string, IImage>();

    public async Task RunAsync(CancellationToken ct)
    {
        var listener = UserNotificationListener.Current;
        var access = await listener.RequestAccessAsync();
        if (Status != null) Status("access=" + access);
        if (access != UserNotificationListenerAccessStatus.Allowed) return;

        var wake = new SemaphoreSlim(0, 1);
        void Changed()
        {
            lock (wake)
                if (wake.CurrentCount == 0) wake.Release();
        }
        using var watcher = Watch(Changed);
        var seen = new HashSet<uint>();
        var first = true;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var list = await Limit(10, async delegate { return await listener.GetNotificationsAsync(NotificationKinds.Toast); });
                foreach (var n in list)
                {
                    if (!seen.Add(n.Id)) continue;
                    if (first) continue;
                    await Deliver(n);
                }
                first = false;
            }
            catch (Exception e)
            {
                if (Status != null) Status("ERR " + e.Message);
            }

            try
            {
                if (await wake.WaitAsync(watcher == null ? 500 : 2000, ct))
                {
                    // Wait for Windows to finish publishing the toast
                    await Task.Delay(100, ct);
                    wake.Wait(0);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
        }
    }

    FileSystemWatcher Watch(Action changed)
    {
        try
        {
            return WpnDatabase.Watch(changed);
        }
        catch (Exception e)
        {
            Status?.Invoke("notification polling: " + e.Message);
            return null;
        }
    }

    static Task<T> Limit<T>(int seconds, Func<Task<T>> work)
    {
        return Task.Run(work).WaitAsync(TimeSpan.FromSeconds(seconds));
    }

    async Task Deliver(UserNotification n)
    {
        NotificationItem item = null;
        try
        {
            item = await Limit(8, delegate { return Convert(n); });
        }
        catch (Exception e)
        {
            if (Status != null) Status("TOAST ERR id=" + n.Id + " " + e.Message);
        }

        try
        {
            if (item == null) item = await Limit(3, delegate { return Task.FromResult(Plain(n)); });
            if (Received != null) Received(item);
        }
        catch (Exception e)
        {
            if (Status != null) Status("TOAST LOST id=" + n.Id + " " + e.Message);
        }
    }

    static NotificationItem Plain(UserNotification n)
    {
        var title = "";
        var body = "";
        var binding = n.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric);
        if (binding != null)
        {
            var texts = binding.GetTextElements();
            for (var i = 0; i < texts.Count; i++)
            {
                if (i == 0) title = texts[i].Text;
                else if (body.Length == 0) body = texts[i].Text;
                else body += "\n" + texts[i].Text;
            }
        }

        var item = new NotificationItem(n.Id, "", title, body, n.CreationTime.LocalDateTime);
        try
        {
            item.Aumid = n.AppInfo.AppUserModelId;
            item.App = n.AppInfo.DisplayInfo.DisplayName;
        }
        catch (Exception)
        {
        }
        return item;
    }

    async Task<NotificationItem> Convert(UserNotification n)
    {
        var item = Plain(n);
        if (item.Aumid != null) item.Icon = await LoadLogo(n.AppInfo);

        var xml = await WpnDatabase.ReadPayload(n.Id);
        if (xml != null) await ToastParser.Fill(item, xml);
        else if (Status != null) Status("NO PAYLOAD id=" + n.Id);

        if (Status != null && item.Aumid != null) Status("ACT " + item.Aumid + " clsid=" + Activation.FindActivator(item.Aumid));
        return item;
    }

    async Task<IImage> LoadLogo(AppInfo info)
    {
        var key = info.AppUserModelId;
        IImage cached;
        if (logos.TryGetValue(key, out cached)) return cached;

        IImage result = null;
        try
        {
            var reference = info.DisplayInfo.GetLogo(new Windows.Foundation.Size(64, 64));
            if (reference != null)
            {
                using var stream = await reference.OpenReadAsync();
                var ms = new MemoryStream();
                stream.AsStreamForRead().CopyTo(ms);
                result = ImageLoader.Decode(ms.ToArray());
            }
        }
        catch (Exception e)
        {
            if (Status != null) Status("LOGO ERR " + key + " " + e.Message);
        }
        if (result == null) result = ShellIcon.Get(key, 64);
        logos[key] = result;
        return result;
    }
}