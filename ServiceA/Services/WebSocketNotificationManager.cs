using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace ServiceA.Services;

public class WebSocketNotificationManager
{
    private readonly ConcurrentDictionary<string, ClientConnection> _clients = new();
    private readonly HashSet<string> _validResourceIds;

    public WebSocketNotificationManager()
    {
        var configPath = FindConfigFile();
        using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
        var items = doc.RootElement.GetProperty("initialResources");
        _validResourceIds = items.EnumerateArray()
            .Select(i => i.GetProperty("resourceId").GetString()!.ToUpperInvariant())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public async Task HandleClientAsync(WebSocket socket)
    {
        var clientId = Guid.NewGuid().ToString("N");
        var conn = new ClientConnection(socket);
        _clients[clientId] = conn;

        var buffer = new byte[4096];

        try
        {
            while (socket.State == WebSocketState.Open)
            {
                var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closed by client", CancellationToken.None);
                    break;
                }

                if (result.MessageType != WebSocketMessageType.Text)
                    continue;

                var message = Encoding.UTF8.GetString(buffer, 0, result.Count);
                await ProcessClientMessageAsync(conn, message);
            }
        }
        catch (WebSocketException)
        {
            // Client disconnected abruptly
        }
        finally
        {
            _clients.TryRemove(clientId, out _);
        }
    }

    private async Task ProcessClientMessageAsync(ClientConnection conn, string rawJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                await SendJsonAsync(conn, new
                {
                    type = "error",
                    error = "Subscription payload must be a JSON object."
                });
                return;
            }

            if (root.TryGetProperty("action", out var actionProp))
            {
                var action = actionProp.GetString();
                if (!string.Equals(action, "subscribe", StringComparison.OrdinalIgnoreCase))
                {
                    await SendJsonAsync(conn, new
                    {
                        type = "error",
                        error = $"Unsupported action '{action}'. Expected 'subscribe'."
                    });
                    return;
                }
            }

            if (!root.TryGetProperty("resourceId", out var resProp) ||
                resProp.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(resProp.GetString()))
            {
                await SendJsonAsync(conn, new
                {
                    type = "error",
                    error = "Validation error: 'resourceId' is required."
                });
                return;
            }

            var resourceId = resProp.GetString()!.Trim().ToUpperInvariant();

            if (!_validResourceIds.Contains(resourceId))
            {
                await SendJsonAsync(conn, new
                {
                    type = "error",
                    error = $"Validation error: Unknown resourceId '{resourceId}'. Valid resources: {string.Join(", ", _validResourceIds)}."
                });
                return;
            }

            lock (conn.Subscriptions)
            {
                conn.Subscriptions.Add(resourceId);
            }

            await SendJsonAsync(conn, new
            {
                type = "ack",
                status = "subscribed",
                resourceId,
                message = $"Subscribed to real-time updates for {resourceId}."
            });
        }
        catch (JsonException)
        {
            await SendJsonAsync(conn, new
            {
                type = "error",
                error = "Validation error: Invalid JSON format."
            });
        }
    }

    public async Task NotifyAsync(string transactionId, string resourceId, string eventType, int remainingCapacity)
    {
        var payload = new
        {
            transactionId,
            resourceId = resourceId.ToUpperInvariant(),
            eventType,
            remainingCapacity
        };

        var subscribers = _clients.Values.Where(c =>
        {
            if (c.Socket.State != WebSocketState.Open) return false;
            lock (c.Subscriptions)
            {
                return c.Subscriptions.Contains(resourceId);
            }
        }).ToList();

        foreach (var client in subscribers)
        {
            await SendJsonAsync(client, payload);
        }
    }

    private static async Task SendJsonAsync(ClientConnection conn, object data)
    {
        if (conn.Socket.State != WebSocketState.Open) return;

        var json = JsonSerializer.Serialize(data);
        var bytes = Encoding.UTF8.GetBytes(json);

        await conn.SendLock.WaitAsync();
        try
        {
            if (conn.Socket.State == WebSocketState.Open)
            {
                await conn.Socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, CancellationToken.None);
            }
        }
        finally
        {
            conn.SendLock.Release();
        }
    }

    private static string FindConfigFile()
    {
        string[] candidates =
        {
            Path.Combine(Directory.GetCurrentDirectory(), "assignment-config.json"),
            Path.Combine(AppContext.BaseDirectory, "assignment-config.json"),
            Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "assignment-config.json"))
        };
        return candidates.FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException("assignment-config.json not found.");
    }

    private class ClientConnection
    {
        public WebSocket Socket { get; }
        public HashSet<string> Subscriptions { get; } = new(StringComparer.OrdinalIgnoreCase);
        public SemaphoreSlim SendLock { get; } = new(1, 1);

        public ClientConnection(WebSocket socket) => Socket = socket;
    }
}