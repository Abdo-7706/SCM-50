
using System.Net.WebSockets;
using System.Text;

var url = GetArg(args, "--url") ?? "ws://localhost:5001/ws";
var resourceId = GetArg(args, "--resource") ?? "50-R1";
var token = GetArg(args, "--token");
var testValidation = args.Contains("--test-validation");

using var client = new ClientWebSocket();

if (!string.IsNullOrWhiteSpace(token))
{
    client.Options.SetRequestHeader("Authorization", $"Bearer {token}");
}

Console.WriteLine($"[WsClient] Connecting to {url} ...");
try
{
    await client.ConnectAsync(new Uri(url), CancellationToken.None);
    Console.WriteLine("[WsClient] Connected! Connection is open.");
}
catch (Exception ex)
{
    Console.WriteLine($"[WsClient] Connection failed: {ex.Message}");
    return;
}

// Optional: demonstrate validation error on invalid resource before valid subscription
if (testValidation)
{
    var invalidSub = """{"action":"subscribe","resourceId":"50-INVALID"}""";
    Console.WriteLine($"[WsClient] Sending invalid subscription: {invalidSub}");
    await SendTextAsync(client, invalidSub);
    var errReply = await ReceiveTextAsync(client);
    Console.WriteLine($"[WsClient] Server validation reply: {errReply}");
}

// Send valid JSON subscription
var subscribeJson = $"{{\"action\":\"subscribe\",\"resourceId\":\"{resourceId}\"}}";
Console.WriteLine($"[WsClient] Sending subscription: {subscribeJson}");
await SendTextAsync(client, subscribeJson);

// Keep listening on the SAME open connection
while (client.State == WebSocketState.Open)
{
    var msg = await ReceiveTextAsync(client);
    if (msg is null) break;
    Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] Received: {msg}");
}

Console.WriteLine("[WsClient] Connection closed.");

static async Task SendTextAsync(ClientWebSocket ws, string text)
{
    var bytes = Encoding.UTF8.GetBytes(text);
    await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, CancellationToken.None);
}

static async Task<string?> ReceiveTextAsync(ClientWebSocket ws)
{
    var buffer = new byte[4096];
    var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
    if (result.MessageType == WebSocketMessageType.Close) return null;
    return Encoding.UTF8.GetString(buffer, 0, result.Count);
}

static string? GetArg(string[] args, string key)
{
    for (int i = 0; i < args.Length - 1; i++)
    {
        if (args[i].Equals(key, StringComparison.OrdinalIgnoreCase))
            return args[i + 1];
    }
    return null;
}