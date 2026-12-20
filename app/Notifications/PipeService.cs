using System;
using System.IO;
using System.IO.Pipes;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace u5shell;

public class PipeService
{
    public const string PipeName = "u5shell";

    public event Action<NotificationItem> Received;
    public event Action<string> Status;

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using (var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
                {
                    await server.WaitForConnectionAsync(ct);
                    using (var reader = new StreamReader(server, new UTF8Encoding(false)))
                    {
                        // A stalled sender would block the next connection
                        var json = await reader.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(5));
                        if (json.Length > 1000000) continue;
                        var item = await Parse(json);
                        if (item != null && Received != null) Received(item);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e)
            {
                if (Status != null) Status("PIPE ERR " + e.Message);
                await Task.Delay(500);
            }
        }
    }

    async Task<NotificationItem> Parse(string json)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var item = new NotificationItem(0, Str(root, "app"), Str(root, "title"), Str(root, "body"), DateTime.Now);
            if (item.App.Length == 0) item.App = "u5shell";
            item.Icon = await ImageLoader.Load(Str(root, "icon"));
            item.Image = await ImageLoader.Load(Str(root, "image"));

            JsonElement actions;
            if (root.TryGetProperty("actions", out actions) && actions.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in actions.EnumerateArray())
                {
                    if (item.Actions.Count >= 4) break;
                    if (a.ValueKind != JsonValueKind.Object) continue;
                    var action = new ActionItem();
                    action.Label = Str(a, "label");
                    action.Command = Str(a, "command");
                    action.Args = Str(a, "args");
                    if (action.Label.Length == 0) continue;
                    item.Actions.Add(action);
                }
            }
            return item;
        }
    }

    static string Str(JsonElement e, string name)
    {
        JsonElement v;
        if (!e.TryGetProperty(name, out v)) return "";
        if (v.ValueKind != JsonValueKind.String) return "";
        return v.GetString();
    }
}