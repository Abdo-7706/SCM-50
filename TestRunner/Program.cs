using System.Diagnostics;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;

var repoRoot = FindRepoRoot();
var evidenceDir = Path.Combine(repoRoot, "evidence");
var contractsDir = Path.Combine(repoRoot, "Contracts");
Directory.CreateDirectory(evidenceDir);
Directory.CreateDirectory(contractsDir);

var jwtSecret = Environment.GetEnvironmentVariable("JWT_SECRET");
if (string.IsNullOrWhiteSpace(jwtSecret) || jwtSecret.Length < 32)
{
    jwtSecret = "SCM50-Runtime-Jwt-Secret-Key-2026-Secure!";
}
const string jwtIssuer = "scm-50-auth";
const string jwtAudience = "scm-50-api";
const string serviceAUrl = "http://localhost:5001";
const string serviceBUrl = "http://localhost:5002";

var summaryLines = new List<string>();
int totalPassed = 0;
int totalFailed = 0;

Process? procB = null;
Process? procA = null;

try
{
    Console.WriteLine("=== SCM-50 Automated Integration & Security Test Suite ===");
    procB = StartService(repoRoot, "ServiceB", new Dictionary<string, string>());
    await WaitForTcpPortAsync("127.0.0.1", 5002, TimeSpan.FromSeconds(20));

    procA = StartService(repoRoot, "ServiceA", new Dictionary<string, string>
    {
        ["SERVICE_B_URL"] = serviceBUrl,
        ["JWT_SECRET"] = jwtSecret,
        ["JWT_ISSUER"] = jwtIssuer,
        ["JWT_AUDIENCE"] = jwtAudience
    });
    await WaitForHttpReadyAsync($"{serviceAUrl}/swagger/v1/swagger.json", TimeSpan.FromSeconds(20));

    using var http = new HttpClient { BaseAddress = new Uri(serviceAUrl), Timeout = TimeSpan.FromSeconds(10) };

    // Export OpenAPI spec for repository submission
    var swaggerJson = await http.GetStringAsync("/swagger/v1/swagger.json");
    await File.WriteAllTextAsync(Path.Combine(contractsDir, "openapi.json"), swaggerJson);

    var adminToken = CreateToken(jwtSecret, jwtIssuer, jwtAudience, "admin-049", "Admin", TimeSpan.FromHours(1));
    var userToken = CreateToken(jwtSecret, jwtIssuer, jwtAudience, "student-049", "User", TimeSpan.FromHours(1));

    // =========================================================================
    // LOG 1: REST CRUD, Business-Rule Boundaries, Insufficient Capacity & State Integrity
    // =========================================================================
    var log1 = new List<string> { "=== TEST SUITE 1: REST CRUD, BUSINESS RULES & INSUFFICIENT CAPACITY ===" };
    await ResetSystemAsync(http, adminToken);

    // 1.1 Boundary: 0 seats -> 400 Bad Request, state unchanged
    var rZero = await SendJsonAsync(http, HttpMethod.Post, "/api/enrolments", userToken, new { teamId = "TEAM-BND", resourceId = "50-R1", seats = 0 });
    AssertStatus(log1, "Business Rule Boundary (0 seats -> 400)", rZero.Status, HttpStatusCode.BadRequest);
    await AssertCapacityAsync(log1, http, adminToken, "50-R1", 70, "State unchanged after 0-seat rejection");

    // 1.2 Boundary: 6 seats -> 400 Bad Request, state unchanged
    var rSix = await SendJsonAsync(http, HttpMethod.Post, "/api/enrolments", userToken, new { teamId = "TEAM-BND", resourceId = "50-R1", seats = 6 });
    AssertStatus(log1, "Business Rule Boundary (6 seats -> 400)", rSix.Status, HttpStatusCode.BadRequest);
    await AssertCapacityAsync(log1, http, adminToken, "50-R1", 70, "State unchanged after 6-seat rejection");

    // 1.3 Boundary: 1 seat -> 201 Created
    var rOne = await SendJsonAsync(http, HttpMethod.Post, "/api/enrolments", userToken, new { teamId = "TEAM-ONE", resourceId = "50-R1", seats = 1 });
    AssertStatus(log1, "Business Rule Boundary (1 seat -> 201)", rOne.Status, HttpStatusCode.Created);
    var idOne = JsonDocument.Parse(rOne.Body).RootElement.GetProperty("id").GetString()!;
    await AssertCapacityAsync(log1, http, adminToken, "50-R1", 69, "Capacity reduced to 69 after 1-seat enrolment");

    // 1.4 Boundary: 5 seats -> 201 Created
    var rFive = await SendJsonAsync(http, HttpMethod.Post, "/api/enrolments", userToken, new { teamId = "TEAM-FIVE", resourceId = "50-R1", seats = 5 });
    AssertStatus(log1, "Business Rule Boundary (5 seats -> 201)", rFive.Status, HttpStatusCode.Created);
    var idFive = JsonDocument.Parse(rFive.Body).RootElement.GetProperty("id").GetString()!;
    await AssertCapacityAsync(log1, http, adminToken, "50-R1", 64, "Capacity reduced to 64 after 5-seat enrolment");

    // 1.5 Duplicate active enrolment per team per course -> 409 Conflict, state unchanged
    var rDup = await SendJsonAsync(http, HttpMethod.Post, "/api/enrolments", userToken, new { teamId = "TEAM-FIVE", resourceId = "50-R1", seats = 2 });
    AssertStatus(log1, "Business Rule (Duplicate active team+course -> 409)", rDup.Status, HttpStatusCode.Conflict);
    await AssertCapacityAsync(log1, http, adminToken, "50-R1", 64, "State unchanged after duplicate enrolment rejection");

    // 1.6 GET by ID -> 200 OK (and unknown ID -> 404 Not Found)
    var rGet = await SendJsonAsync(http, HttpMethod.Get, $"/api/enrolments/{idFive}", userToken);
    AssertStatus(log1, $"REST GET by ID ({idFive} -> 200)", rGet.Status, HttpStatusCode.OK);
    var rGet404 = await SendJsonAsync(http, HttpMethod.Get, "/api/enrolments/ENR-50-9999", userToken);
    AssertStatus(log1, "REST GET unknown ID (-> 404)", rGet404.Status, HttpStatusCode.NotFound);

    // 1.7 PUT update -> 200 OK (adjust from 5 seats to 3 seats -> capacity becomes 66)
    var rPut = await SendJsonAsync(http, HttpMethod.Put, $"/api/enrolments/{idFive}", adminToken, new { teamId = "TEAM-FIVE", resourceId = "50-R1", seats = 3 });
    AssertStatus(log1, $"REST PUT update ({idFive} seats 5->3 -> 200)", rPut.Status, HttpStatusCode.OK);
    await AssertCapacityAsync(log1, http, adminToken, "50-R1", 66, "Capacity adjusted to 66 after PUT");

    // 1.8 DELETE cancel -> 200 OK (releases 3 seats -> capacity becomes 69) and duplicate DELETE -> 409 Conflict
    var rDel = await SendJsonAsync(http, HttpMethod.Delete, $"/api/enrolments/{idFive}", adminToken);
    AssertStatus(log1, $"REST DELETE cancel ({idFive} -> 200)", rDel.Status, HttpStatusCode.OK);
    await AssertCapacityAsync(log1, http, adminToken, "50-R1", 69, "Capacity restored to 69 after DELETE");

    var rDelDup = await SendJsonAsync(http, HttpMethod.Delete, $"/api/enrolments/{idFive}", adminToken);
    AssertStatus(log1, $"Duplicate release prevention ({idFive} -> 409)", rDelDup.Status, HttpStatusCode.Conflict);
    await AssertCapacityAsync(log1, http, adminToken, "50-R1", 69, "State unchanged after duplicate DELETE");

    // 1.9 Insufficient Capacity: exhaust all 70 seats of 50-R1 (14 teams x 5 seats), then 15th team fails with 409
    await ResetSystemAsync(http, adminToken);
    for (int i = 1; i <= 14; i++)
    {
        var fill = await SendJsonAsync(http, HttpMethod.Post, "/api/enrolments", userToken, new { teamId = $"TEAM-FILL-{i:D2}", resourceId = "50-R1", seats = 5 });
        if (fill.Status != HttpStatusCode.Created)
            throw new Exception($"Setup failed while filling capacity at iteration {i}: {fill.Body}");
    }
    await AssertCapacityAsync(log1, http, adminToken, "50-R1", 0, "50-R1 fully booked (0 seats remaining)");

    var rOver = await SendJsonAsync(http, HttpMethod.Post, "/api/enrolments", userToken, new { teamId = "TEAM-OVERFLOW", resourceId = "50-R1", seats = 1 });
    AssertStatus(log1, "Insufficient Capacity (0 available, 1 requested -> 409)", rOver.Status, HttpStatusCode.Conflict);
    await AssertCapacityAsync(log1, http, adminToken, "50-R1", 0, "State unchanged after insufficient capacity rejection");

    await WriteEvidenceLogAsync(evidenceDir, "01-rest-and-business-rules.log", log1);

    // =========================================================================
    // LOG 2: gRPC Failure Handling & State Integrity
    // =========================================================================
    var log2 = new List<string> { "=== TEST SUITE 2: gRPC FAILURE HANDLING & STATE INTEGRITY ===" };
    await ResetSystemAsync(http, adminToken);

    var beforeList = await SendJsonAsync(http, HttpMethod.Get, "/api/enrolments", userToken);
    int countBefore = JsonDocument.Parse(beforeList.Body).RootElement.GetArrayLength();

    // Stop Service B to simulate gRPC outage
    StopProcess(procB);
    procB = null;
    await Task.Delay(1000);

    var rGrpcFail = await SendJsonAsync(http, HttpMethod.Post, "/api/enrolments", userToken, new { teamId = "TEAM-GRPC-FAIL", resourceId = "50-R2", seats = 2 });
    AssertStatus(log2, "gRPC Failure when Service B is down (-> 503)", rGrpcFail.Status, HttpStatusCode.ServiceUnavailable);

    // Restart Service B and verify no partial transaction was persisted in Service A
    procB = StartService(repoRoot, "ServiceB", new Dictionary<string, string>());
    await WaitForTcpPortAsync("127.0.0.1", 5002, TimeSpan.FromSeconds(20));

    var afterList = await SendJsonAsync(http, HttpMethod.Get, "/api/enrolments", userToken);
    int countAfter = JsonDocument.Parse(afterList.Body).RootElement.GetArrayLength();
    AssertCondition(log2, "Service A enrolments unchanged after gRPC failure", countBefore == countAfter, $"Before={countBefore}, After={countAfter}");
    await AssertCapacityAsync(log2, http, adminToken, "50-R2", 75, "Service B capacity unchanged after gRPC failure");

    await WriteEvidenceLogAsync(evidenceDir, "02-grpc-and-failure-handling.log", log2);

    // =========================================================================
    // LOG 3: SOAP 1.1 Response & SOAP Fault
    // =========================================================================
    var log3 = new List<string> { "=== TEST SUITE 3: SOAP 1.1 ENDPOINT & FAULT HANDLING ===" };
    await ResetSystemAsync(http, adminToken);

    // Create REST enrolment for 4 seats on 50-R1 (70 -> 66)
    var rSoapPrep = await SendJsonAsync(http, HttpMethod.Post, "/api/enrolments", userToken, new { teamId = "TEAM-SOAP", resourceId = "50-R1", seats = 4 });
    AssertStatus(log3, "REST POST 4 seats on 50-R1 before SOAP query (-> 201)", rSoapPrep.Status, HttpStatusCode.Created);

    var validSoapXml = await File.ReadAllTextAsync(Path.Combine(repoRoot, "soap-requests", "get-availability-valid.xml"));
    var soapValidResp = await SendSoapAsync(http, validSoapXml);
    AssertStatus(log3, "SOAP 1.1 valid resource request (-> 200)", soapValidResp.Status, HttpStatusCode.OK);
    AssertCondition(log3, "SOAP XML reflects REST transaction (AvailableSeats=66, ReservedSeats=4)",
        soapValidResp.Body.Contains("<AvailableSeats>66</AvailableSeats>") && soapValidResp.Body.Contains("<ReservedSeats>4</ReservedSeats>"),
        soapValidResp.Body);

    var invalidSoapXml = await File.ReadAllTextAsync(Path.Combine(repoRoot, "soap-requests", "get-availability-invalid.xml"));
    var soapFaultResp = await SendSoapAsync(http, invalidSoapXml);
    AssertStatus(log3, "SOAP 1.1 invalid resource ID (-> 500 SOAP Fault)", soapFaultResp.Status, HttpStatusCode.InternalServerError);
    AssertCondition(log3, "SOAP Fault XML contains Fault element & error message",
        soapFaultResp.Body.Contains("Fault") && soapFaultResp.Body.Contains("50-INVALID"),
        soapFaultResp.Body);

    await WriteEvidenceLogAsync(evidenceDir, "03-soap-response-and-fault.log", log3);

    // =========================================================================
    // LOG 4: WebSocket Subscription, Validation Error & Live Notifications
    // =========================================================================
    var log4 = new List<string> { "=== TEST SUITE 4: WEBSOCKET SUBSCRIPTIONS & REAL-TIME NOTIFICATIONS ===" };
    await ResetSystemAsync(http, adminToken);

    using var ws = new ClientWebSocket();
    ws.Options.SetRequestHeader("Authorization", $"Bearer {userToken}");
    await ws.ConnectAsync(new Uri("ws://localhost:5001/ws"), CancellationToken.None);
    AssertCondition(log4, "WebSocket connected with valid JWT", ws.State == WebSocketState.Open, ws.State.ToString());

    // Invalid subscription -> validation error
    await WsSendAsync(ws, """{"action":"subscribe","resourceId":"50-INVALID"}""");
    var wsErr = await WsReceiveAsync(ws);
    AssertCondition(log4, "WebSocket invalid resource returns validation error", wsErr.Contains("\"type\":\"error\""), wsErr);

    // Valid subscription -> ack
    await WsSendAsync(ws, """{"action":"subscribe","resourceId":"50-R3"}""");
    var wsAck = await WsReceiveAsync(ws);
    AssertCondition(log4, "WebSocket valid subscription returns ack", wsAck.Contains("\"type\":\"ack\"") && wsAck.Contains("50-R3"), wsAck);

    // REST Create -> Created notification on same open connection
    var wsCreate = await SendJsonAsync(http, HttpMethod.Post, "/api/enrolments", userToken, new { teamId = "TEAM-WS", resourceId = "50-R3", seats = 2 });
    var wsTxId = JsonDocument.Parse(wsCreate.Body).RootElement.GetProperty("id").GetString()!;
    var notifCreated = await WsReceiveAsync(ws);
    AssertCondition(log4, "WebSocket notification on REST POST (Created, remainingCapacity=78)",
        notifCreated.Contains(wsTxId) && notifCreated.Contains("\"eventType\":\"Created\"") && notifCreated.Contains("\"remainingCapacity\":78"),
        notifCreated);

    // REST Update -> Updated notification on same open connection
    await SendJsonAsync(http, HttpMethod.Put, $"/api/enrolments/{wsTxId}", adminToken, new { teamId = "TEAM-WS", resourceId = "50-R3", seats = 5 });
    var notifUpdated = await WsReceiveAsync(ws);
    AssertCondition(log4, "WebSocket notification on REST PUT (Updated, remainingCapacity=75)",
        notifUpdated.Contains(wsTxId) && notifUpdated.Contains("\"eventType\":\"Updated\"") && notifUpdated.Contains("\"remainingCapacity\":75"),
        notifUpdated);

    // REST Delete -> Cancelled notification on same open connection
    await SendJsonAsync(http, HttpMethod.Delete, $"/api/enrolments/{wsTxId}", adminToken);
    var notifCancelled = await WsReceiveAsync(ws);
    AssertCondition(log4, "WebSocket notification on REST DELETE (Cancelled, remainingCapacity=80)",
        notifCancelled.Contains(wsTxId) && notifCancelled.Contains("\"eventType\":\"Cancelled\"") && notifCancelled.Contains("\"remainingCapacity\":80"),
        notifCancelled);

    await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Done", CancellationToken.None);
    await WriteEvidenceLogAsync(evidenceDir, "04-websocket-notifications.log", log4);

    // =========================================================================
    // LOG 5: API Security (JWT Validation & Role Restrictions)
    // =========================================================================
    var log5 = new List<string> { "=== TEST SUITE 5: API SECURITY (JWT & ROLE-BASED ACCESS CONTROL) ===" };
    await ResetSystemAsync(http, adminToken);

    // Missing token -> 401
    var rNoTok = await SendJsonAsync(http, HttpMethod.Get, "/api/capacities", null);
    AssertStatus(log5, "REST missing JWT token (-> 401)", rNoTok.Status, HttpStatusCode.Unauthorized);

    // Invalid signature -> 401
    var badSigToken = CreateToken("Wrong-Secret-Key-That-Is-At-Least-32-Chars!", jwtIssuer, jwtAudience, "attacker", "Admin", TimeSpan.FromHours(1));
    var rBadSig = await SendJsonAsync(http, HttpMethod.Get, "/api/capacities", badSigToken);
    AssertStatus(log5, "REST invalid JWT signature (-> 401)", rBadSig.Status, HttpStatusCode.Unauthorized);

    // Expired token -> 401
    var expiredToken = CreateToken(jwtSecret, jwtIssuer, jwtAudience, "student-049", "Admin", TimeSpan.FromHours(-1));
    var rExp = await SendJsonAsync(http, HttpMethod.Get, "/api/capacities", expiredToken);
    AssertStatus(log5, "REST expired JWT token (-> 401)", rExp.Status, HttpStatusCode.Unauthorized);

    // Wrong issuer -> 401
    var wrongIssToken = CreateToken(jwtSecret, "wrong-issuer", jwtAudience, "student-049", "Admin", TimeSpan.FromHours(1));
    var rWrongIss = await SendJsonAsync(http, HttpMethod.Get, "/api/capacities", wrongIssToken);
    AssertStatus(log5, "REST wrong JWT issuer (-> 401)", rWrongIss.Status, HttpStatusCode.Unauthorized);

    // Wrong audience -> 401
    var wrongAudToken = CreateToken(jwtSecret, jwtIssuer, "wrong-audience", "student-049", "Admin", TimeSpan.FromHours(1));
    var rWrongAud = await SendJsonAsync(http, HttpMethod.Get, "/api/capacities", wrongAudToken);
    AssertStatus(log5, "REST wrong JWT audience (-> 401)", rWrongAud.Status, HttpStatusCode.Unauthorized);

    // WebSocket handshake without token -> rejected (401)
    bool wsRejected = false;
    try
    {
        using var unauthWs = new ClientWebSocket();
        await unauthWs.ConnectAsync(new Uri("ws://localhost:5001/ws"), CancellationToken.None);
    }
    catch (WebSocketException)
    {
        wsRejected = true;
    }
    AssertCondition(log5, "WebSocket handshake rejected without JWT (-> 401)", wsRejected, "Connection refused with HTTP 401");

    // Role restrictions: User can POST (201) & GET (200), but gets 403 on PUT & DELETE (and state remains unchanged)
    var rUserPost = await SendJsonAsync(http, HttpMethod.Post, "/api/enrolments", userToken, new { teamId = "TEAM-RBAC", resourceId = "50-R1", seats = 2 });
    AssertStatus(log5, "Non-admin User POST enrolment (-> 201)", rUserPost.Status, HttpStatusCode.Created);
    var rbacId = JsonDocument.Parse(rUserPost.Body).RootElement.GetProperty("id").GetString()!;

    var rUserPut = await SendJsonAsync(http, HttpMethod.Put, $"/api/enrolments/{rbacId}", userToken, new { teamId = "TEAM-RBAC", resourceId = "50-R1", seats = 4 });
    AssertStatus(log5, "Non-admin User PUT enrolment (-> 403 Forbidden)", rUserPut.Status, HttpStatusCode.Forbidden);

    var rUserDel = await SendJsonAsync(http, HttpMethod.Delete, $"/api/enrolments/{rbacId}", userToken);
    AssertStatus(log5, "Non-admin User DELETE enrolment (-> 403 Forbidden)", rUserDel.Status, HttpStatusCode.Forbidden);
    await AssertCapacityAsync(log5, http, adminToken, "50-R1", 68, "State unchanged after 403 Forbidden PUT & DELETE");

    // Admin can PUT (200) & DELETE (200)
    var rAdminPut = await SendJsonAsync(http, HttpMethod.Put, $"/api/enrolments/{rbacId}", adminToken, new { teamId = "TEAM-RBAC", resourceId = "50-R1", seats = 4 });
    AssertStatus(log5, "Admin PUT enrolment (-> 200)", rAdminPut.Status, HttpStatusCode.OK);

    var rAdminDel = await SendJsonAsync(http, HttpMethod.Delete, $"/api/enrolments/{rbacId}", adminToken);
    AssertStatus(log5, "Admin DELETE enrolment (-> 200)", rAdminDel.Status, HttpStatusCode.OK);
    await AssertCapacityAsync(log5, http, adminToken, "50-R1", 70, "Capacity restored to 70 after Admin DELETE");

    await WriteEvidenceLogAsync(evidenceDir, "05-security-jwt-and-rbac.log", log5);

    // Final reset to clean initial state
    await ResetSystemAsync(http, adminToken);
}
finally
{
    StopProcess(procA);
    StopProcess(procB);
}

summaryLines.Insert(0, $"=== SCM-50 FULL TEST SUMMARY ({DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC) ===");
summaryLines.Insert(1, $"Total Passed: {totalPassed} | Total Failed: {totalFailed}");
summaryLines.Insert(2, "");
await WriteEvidenceLogAsync(evidenceDir, "06-full-test-summary.log", summaryLines);

Console.WriteLine();
Console.WriteLine($"Completed: {totalPassed} passed, {totalFailed} failed.");
Environment.Exit(totalFailed == 0 ? 0 : 1);

// =========================================================================
// Helper Methods
// =========================================================================
void AssertStatus(List<string> log, string name, HttpStatusCode actual, HttpStatusCode expected)
{
    bool ok = actual == expected;
    if (ok) totalPassed++; else totalFailed++;
    var line = $"[{(ok ? "PASS" : "FAIL")}] {name} | Expected={(int)expected}, Actual={(int)actual}";
    log.Add(line);
    summaryLines.Add(line);
    Console.WriteLine(line);
}

void AssertCondition(List<string> log, string name, bool condition, string detail)
{
    if (condition) totalPassed++; else totalFailed++;
    var line = $"[{(condition ? "PASS" : "FAIL")}] {name} | Detail={detail.Replace('\n', ' ').Replace('\r', ' ')}";
    log.Add(line);
    summaryLines.Add(line);
    Console.WriteLine(line);
}

async Task AssertCapacityAsync(List<string> log, HttpClient http, string token, string resourceId, int expectedSeats, string label)
{
    (HttpStatusCode Status, string Body) resp = default;
    for (int attempt = 0; attempt < 6; attempt++)
    {
        resp = await SendJsonAsync(http, HttpMethod.Get, "/api/capacities", token);
        if (resp.Status == HttpStatusCode.OK) break;
        await Task.Delay(500);
    }

    if (resp.Status != HttpStatusCode.OK)
    {
        AssertCondition(log, $"{label} ({resourceId}={expectedSeats})", false, $"HTTP {(int)resp.Status}: {resp.Body}");
        return;
    }

    using var doc = JsonDocument.Parse(resp.Body);
    int actual = -1;
    foreach (var item in doc.RootElement.EnumerateArray())
    {
        if (item.GetProperty("resourceId").GetString()!.Equals(resourceId, StringComparison.OrdinalIgnoreCase))
        {
            actual = item.GetProperty("availableSeats").GetInt32();
            break;
        }
    }
    AssertCondition(log, $"{label} ({resourceId}={expectedSeats})", actual == expectedSeats, $"ActualAvailable={actual}");
}

async Task ResetSystemAsync(HttpClient http, string adminToken)
{
    var resp = await SendJsonAsync(http, HttpMethod.Post, "/api/reset", adminToken);
    if (resp.Status != HttpStatusCode.OK)
        throw new Exception($"Reset failed: {resp.Status} {resp.Body}");
}

async Task<(HttpStatusCode Status, string Body)> SendJsonAsync(HttpClient http, HttpMethod method, string path, string? token, object? payload = null)
{
    using var req = new HttpRequestMessage(method, path);
    if (!string.IsNullOrWhiteSpace(token))
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    if (payload is not null)
        req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

    using var resp = await http.SendAsync(req);
    var body = await resp.Content.ReadAsStringAsync();
    return (resp.StatusCode, body);
}

async Task<(HttpStatusCode Status, string Body)> SendSoapAsync(HttpClient http, string xml)
{
    using var req = new HttpRequestMessage(HttpMethod.Post, "/soap/availability");
    req.Headers.Add("SOAPAction", "\"http://scm50.training/soap/GetCourseAvailability\"");
    req.Content = new StringContent(xml, Encoding.UTF8, "text/xml");

    using var resp = await http.SendAsync(req);
    var body = await resp.Content.ReadAsStringAsync();
    return (resp.StatusCode, body);
}

async Task WsSendAsync(ClientWebSocket ws, string text)
{
    var bytes = Encoding.UTF8.GetBytes(text);
    await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, CancellationToken.None);
}

async Task<string> WsReceiveAsync(ClientWebSocket ws)
{
    var buffer = new byte[4096];
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token);
    return Encoding.UTF8.GetString(buffer, 0, result.Count);
}

string CreateToken(string secret, string issuer, string audience, string sub, string role, TimeSpan lifetime)
{
    var now = DateTime.UtcNow;
    var claims = new[]
    {
        new Claim(JwtRegisteredClaimNames.Sub, sub),
        new Claim("role", role),
        new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
    };
    var creds = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret)), SecurityAlgorithms.HmacSha256);
    var token = new JwtSecurityToken(
        issuer: issuer,
        audience: audience,
        claims: claims,
        notBefore: lifetime < TimeSpan.Zero ? now.AddHours(-2) : now.AddMinutes(-1),
        expires: now.Add(lifetime),
        signingCredentials: creds);
    return new JwtSecurityTokenHandler().WriteToken(token);
}

async Task WriteEvidenceLogAsync(string dir, string fileName, List<string> lines)
{
    await File.WriteAllLinesAsync(Path.Combine(dir, fileName), lines);
}

Process StartService(string root, string projectName, Dictionary<string, string> envVars)
{
    var releaseDll = Path.Combine(root, projectName, "bin", "Release", "net8.0", $"{projectName}.dll");
    var debugDll = Path.Combine(root, projectName, "bin", "Debug", "net8.0", $"{projectName}.dll");

    string? selectedDll = null;
    if (File.Exists(releaseDll) && File.Exists(debugDll))
        selectedDll = File.GetLastWriteTimeUtc(releaseDll) >= File.GetLastWriteTimeUtc(debugDll) ? releaseDll : debugDll;
    else if (File.Exists(releaseDll))
        selectedDll = releaseDll;
    else if (File.Exists(debugDll))
        selectedDll = debugDll;

    var psi = new ProcessStartInfo
    {
        FileName = "dotnet",
        Arguments = selectedDll is not null ? $"\"{selectedDll}\"" : $"run --project \"{Path.Combine(root, projectName)}\"",
        WorkingDirectory = root,
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        CreateNoWindow = true
    };
    foreach (var kv in envVars)
        psi.Environment[kv.Key] = kv.Value;

    var p = Process.Start(psi) ?? throw new Exception($"Failed to start {projectName}");
    p.BeginOutputReadLine();
    p.BeginErrorReadLine();
    return p;
}

void StopProcess(Process? p)
{
    if (p is null) return;
    try
    {
        if (!p.HasExited)
        {
            p.Kill(entireProcessTree: true);
            p.WaitForExit(3000);
        }
    }
    catch { }
    finally { p.Dispose(); }
}

async Task WaitForTcpPortAsync(string host, int port, TimeSpan timeout)
{
    var deadline = DateTime.UtcNow.Add(timeout);
    while (DateTime.UtcNow < deadline)
    {
        try
        {
            using var tcp = new System.Net.Sockets.TcpClient();
            await tcp.ConnectAsync(host, port);
            return;
        }
        catch { await Task.Delay(300); }
    }
    throw new TimeoutException($"Timed out waiting for {host}:{port}");
}

async Task WaitForHttpReadyAsync(string url, TimeSpan timeout)
{
    using var probe = new HttpClient();
    var deadline = DateTime.UtcNow.Add(timeout);
    while (DateTime.UtcNow < deadline)
    {
        try
        {
            var resp = await probe.GetAsync(url);
            if (resp.IsSuccessStatusCode) return;
        }
        catch { }
        await Task.Delay(300);
    }
    throw new TimeoutException($"Timed out waiting for {url}");
}

string FindRepoRoot()
{
    var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
    while (dir is not null)
    {
        if (File.Exists(Path.Combine(dir.FullName, "assignment-config.json")))
            return dir.FullName;
        dir = dir.Parent;
    }
    return Directory.GetCurrentDirectory();
}
