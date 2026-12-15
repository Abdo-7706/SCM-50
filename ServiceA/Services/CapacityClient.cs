using System.Net.Http.Json;
using System.Text.Json;
using ServiceA.Models;

namespace ServiceA.Services;

public interface ICapacityClient
{
    Task<(bool Success, int StatusCode, string Error)> ReserveAsync(string txId, string resourceId, int seats);
    Task<(bool Success, int StatusCode, string Error)> AdjustAsync(string txId, string newResourceId, int newSeats);
    Task<(bool Success, int StatusCode, string Error)> ReleaseAsync(string txId);
    Task<List<CourseCapacityDto>?> GetAllCapacitiesAsync();
    Task<bool> ResetAsync();
}

public class HttpCapacityClient : ICapacityClient
{
    private readonly HttpClient _http;

    public HttpCapacityClient(HttpClient http) => _http = http;

    public async Task<(bool Success, int StatusCode, string Error)> ReserveAsync(string txId, string resourceId, int seats)
        => await PostCommandAsync("/internal/capacity/reserve", new { TransactionId = txId, ResourceId = resourceId, Seats = seats });

    public async Task<(bool Success, int StatusCode, string Error)> AdjustAsync(string txId, string newResourceId, int newSeats)
        => await PostCommandAsync("/internal/capacity/adjust", new { TransactionId = txId, NewResourceId = newResourceId, NewSeats = newSeats });

    public async Task<(bool Success, int StatusCode, string Error)> ReleaseAsync(string txId)
        => await PostCommandAsync("/internal/capacity/release", new { TransactionId = txId });

    public async Task<List<CourseCapacityDto>?> GetAllCapacitiesAsync()
    {
        try
        {
            return await _http.GetFromJsonAsync<List<CourseCapacityDto>>("/internal/capacity");
        }
        catch
        {
            return null;
        }
    }

    public async Task<bool> ResetAsync()
    {
        try
        {
            var resp = await _http.PostAsync("/internal/capacity/reset", null);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private async Task<(bool Success, int StatusCode, string Error)> PostCommandAsync(string path, object payload)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync(path, payload);
            if (resp.IsSuccessStatusCode)
                return (true, (int)resp.StatusCode, "");

            var body = await resp.Content.ReadAsStringAsync();
            var errorMsg = ExtractError(body, resp.ReasonPhrase ?? "Service B error");
            return (false, (int)resp.StatusCode, errorMsg);
        }
        catch (Exception ex)
        {
            return (false, 503, $"SeatCapacityService (Service B) unreachable: {ex.Message}");
        }
    }

    private static string ExtractError(string json, string fallback)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("error", out var err))
                return err.GetString() ?? fallback;
        }
        catch { }
        return fallback;
    }
}