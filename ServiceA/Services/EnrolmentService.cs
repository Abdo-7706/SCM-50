using System.Text.Json;
using ServiceA.Models;

namespace ServiceA.Services;

public class EnrolmentService
{
    private readonly ICapacityClient _capacityClient;
    private readonly WebSocketNotificationManager _wsManager;
    private readonly SemaphoreSlim _mutex = new(1, 1);
    private readonly Dictionary<string, Enrolment> _enrolments = new(StringComparer.OrdinalIgnoreCase);
    private int _counter = 0;

    public int MinSeats { get; }
    public int MaxSeats { get; }

    public EnrolmentService(ICapacityClient capacityClient, WebSocketNotificationManager wsManager)
    {
        _capacityClient = capacityClient;
        _wsManager = wsManager;

        var configPath = FindConfigFile();
        using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
        var rules = doc.RootElement.GetProperty("businessRules");
        MinSeats = rules.GetProperty("minSeatsPerEnrolment").GetInt32();
        MaxSeats = rules.GetProperty("maxSeatsPerEnrolment").GetInt32();
    }

    public async Task<(bool Success, int StatusCode, string Error, Enrolment? Data)> CreateAsync(EnrolmentRequest req)
    {
        var validationError = ValidateRequest(req);
        if (validationError is not null)
            return (false, 400, validationError, null);

        var teamId = req.TeamId.Trim().ToUpperInvariant();
        var resourceId = req.ResourceId.Trim().ToUpperInvariant();

        await _mutex.WaitAsync();
        try
        {
            bool hasDuplicate = _enrolments.Values.Any(e =>
                e.Status == "Active" &&
                e.TeamId.Equals(teamId, StringComparison.OrdinalIgnoreCase) &&
                e.ResourceId.Equals(resourceId, StringComparison.OrdinalIgnoreCase));

            if (hasDuplicate)
                return (false, 409, $"Team '{teamId}' already has an active enrolment for course '{resourceId}'.", null);

            var nextNum = _counter + 1;
            var txId = $"ENR-50-{nextNum:D4}";

            var capResult = await _capacityClient.ReserveAsync(txId, resourceId, req.Seats);
            if (!capResult.Success)
                return (false, capResult.StatusCode, capResult.Error, null);

            _counter = nextNum;
            var now = DateTime.UtcNow;
            var enrolment = new Enrolment
            {
                Id = txId,
                TeamId = teamId,
                ResourceId = resourceId,
                Seats = req.Seats,
                Status = "Active",
                CreatedAt = now,
                UpdatedAt = now
            };

            _enrolments[txId] = enrolment;

            await _wsManager.NotifyAsync(txId, resourceId, "Created", capResult.AvailableSeats);

            return (true, 201, "", enrolment);
        }
        finally
        {
            _mutex.Release();
        }
    }

    public async Task<Enrolment?> GetByIdAsync(string id)
    {
        await _mutex.WaitAsync();
        try
        {
            return _enrolments.TryGetValue(id.Trim(), out var e) ? e : null;
        }
        finally
        {
            _mutex.Release();
        }
    }

    public async Task<List<Enrolment>> GetAllAsync()
    {
        await _mutex.WaitAsync();
        try
        {
            return _enrolments.Values.ToList();
        }
        finally
        {
            _mutex.Release();
        }
    }

    public async Task<(bool Success, int StatusCode, string Error, Enrolment? Data)> UpdateAsync(string id, EnrolmentRequest req)
    {
        var validationError = ValidateRequest(req);
        if (validationError is not null)
            return (false, 400, validationError, null);

        var teamId = req.TeamId.Trim().ToUpperInvariant();
        var resourceId = req.ResourceId.Trim().ToUpperInvariant();

        await _mutex.WaitAsync();
        try
        {
            if (!_enrolments.TryGetValue(id.Trim(), out var existing))
                return (false, 404, $"Enrolment '{id}' not found.", null);

            if (existing.Status != "Active")
                return (false, 409, $"Cannot update enrolment '{id}' because its status is '{existing.Status}'.", null);

            bool hasDuplicate = _enrolments.Values.Any(e =>
                !e.Id.Equals(existing.Id, StringComparison.OrdinalIgnoreCase) &&
                e.Status == "Active" &&
                e.TeamId.Equals(teamId, StringComparison.OrdinalIgnoreCase) &&
                e.ResourceId.Equals(resourceId, StringComparison.OrdinalIgnoreCase));

            if (hasDuplicate)
                return (false, 409, $"Team '{teamId}' already has another active enrolment for course '{resourceId}'.", null);

            var oldResourceId = existing.ResourceId;
            var capResult = await _capacityClient.AdjustAsync(existing.Id, resourceId, req.Seats);
            if (!capResult.Success)
                return (false, capResult.StatusCode, capResult.Error, null);

            existing.TeamId = teamId;
            existing.ResourceId = resourceId;
            existing.Seats = req.Seats;
            existing.UpdatedAt = DateTime.UtcNow;

            await _wsManager.NotifyAsync(existing.Id, resourceId, "Updated", capResult.AvailableSeats);

            // If course changed, also notify subscribers of the previous course
            if (!oldResourceId.Equals(resourceId, StringComparison.OrdinalIgnoreCase))
            {
                var oldCap = await _capacityClient.GetCapacityByIdAsync(oldResourceId);
                if (oldCap.Found && oldCap.Data is not null)
                {
                    await _wsManager.NotifyAsync(existing.Id, oldResourceId, "Updated", oldCap.Data.AvailableSeats);
                }
            }

            return (true, 200, "", existing);
        }
        finally
        {
            _mutex.Release();
        }
    }

    public async Task<(bool Success, int StatusCode, string Error, Enrolment? Data)> CancelAsync(string id)
    {
        await _mutex.WaitAsync();
        try
        {
            if (!_enrolments.TryGetValue(id.Trim(), out var existing))
                return (false, 404, $"Enrolment '{id}' not found.", null);

            if (existing.Status == "Cancelled")
                return (false, 409, $"Enrolment '{id}' is already cancelled.", null);

            var capResult = await _capacityClient.ReleaseAsync(existing.Id);
            if (!capResult.Success)
                return (false, capResult.StatusCode, capResult.Error, null);

            existing.Status = "Cancelled";
            existing.UpdatedAt = DateTime.UtcNow;

            await _wsManager.NotifyAsync(existing.Id, existing.ResourceId, "Cancelled", capResult.AvailableSeats);

            return (true, 200, "", existing);
        }
        finally
        {
            _mutex.Release();
        }
    }

    public async Task<bool> ResetAllAsync()
    {
        await _mutex.WaitAsync();
        try
        {
            var ok = await _capacityClient.ResetAsync();
            if (!ok) return false;
            _enrolments.Clear();
            _counter = 0;
            return true;
        }
        finally
        {
            _mutex.Release();
        }
    }

    private string? ValidateRequest(EnrolmentRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.TeamId))
            return "TeamId is required.";
        if (string.IsNullOrWhiteSpace(req.ResourceId))
            return "ResourceId is required (e.g., 50-R1, 50-R2, 50-R3).";
        if (req.Seats < MinSeats || req.Seats > MaxSeats)
            return $"Business rule violation: Seats must be between {MinSeats} and {MaxSeats} per enrolment.";
        return null;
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
}