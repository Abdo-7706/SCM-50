using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://0.0.0.0:5002");

var app = builder.Build();

var capacityStore = new CapacityStore();

app.MapGet("/internal/capacity", () => Results.Ok(capacityStore.GetAll()));

app.MapGet("/internal/capacity/{resourceId}", (string resourceId) =>
{
    var res = capacityStore.GetById(resourceId);
    return res is null
        ? Results.NotFound(new { error = $"Resource '{resourceId}' not found." })
        : Results.Ok(res);
});

app.MapPost("/internal/capacity/reserve", (ReserveRequest req) =>
{
    var result = capacityStore.Reserve(req.TransactionId, req.ResourceId, req.Seats);
    return result.Success
        ? Results.Ok(new { message = "Reserved", availableSeats = result.AvailableSeats })
        : Results.Json(new { error = result.Error }, statusCode: result.StatusCode);
});

app.MapPost("/internal/capacity/adjust", (AdjustRequest req) =>
{
    var result = capacityStore.Adjust(req.TransactionId, req.NewResourceId, req.NewSeats);
    return result.Success
        ? Results.Ok(new { message = "Adjusted", availableSeats = result.AvailableSeats })
        : Results.Json(new { error = result.Error }, statusCode: result.StatusCode);
});

app.MapPost("/internal/capacity/release", (ReleaseRequest req) =>
{
    var result = capacityStore.Release(req.TransactionId);
    return result.Success
        ? Results.Ok(new { message = "Released", availableSeats = result.AvailableSeats })
        : Results.Json(new { error = result.Error }, statusCode: result.StatusCode);
});

app.MapPost("/internal/capacity/reset", () =>
{
    capacityStore.Reset();
    return Results.Ok(new { message = "Service B reset to initial capacities.", resources = capacityStore.GetAll() });
});

app.Run();

public record ReserveRequest(string TransactionId, string ResourceId, int Seats);
public record AdjustRequest(string TransactionId, string NewResourceId, int NewSeats);
public record ReleaseRequest(string TransactionId);

public class CourseCapacity
{
    public string ResourceId { get; set; } = "";
    public string CourseName { get; set; } = "";
    public int InitialCapacity { get; set; }
    public int AvailableSeats { get; set; }
    public int ReservedSeats { get; set; }
}

public class ReservationEntry
{
    public string TransactionId { get; set; } = "";
    public string ResourceId { get; set; } = "";
    public int Seats { get; set; }
    public bool Released { get; set; }
}

public class CapacityStore
{
    private readonly object _lock = new();
    private readonly Dictionary<string, CourseCapacity> _resources = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ReservationEntry> _reservations = new(StringComparer.OrdinalIgnoreCase);

    public CapacityStore() => Reset();

    public void Reset()
    {
        lock (_lock)
        {
            _resources.Clear();
            _reservations.Clear();

            var configPath = FindConfigFile();
            using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
            var items = doc.RootElement.GetProperty("initialResources");

            foreach (var item in items.EnumerateArray())
            {
                var id = item.GetProperty("resourceId").GetString()!;
                var name = item.GetProperty("courseName").GetString()!;
                var cap = item.GetProperty("initialCapacity").GetInt32();

                _resources[id] = new CourseCapacity
                {
                    ResourceId = id,
                    CourseName = name,
                    InitialCapacity = cap,
                    AvailableSeats = cap,
                    ReservedSeats = 0
                };
            }
        }
    }

    public List<CourseCapacity> GetAll()
    {
        lock (_lock) return _resources.Values.ToList();
    }

    public CourseCapacity? GetById(string resourceId)
    {
        lock (_lock) return _resources.TryGetValue(resourceId.Trim(), out var r) ? r : null;
    }

    public (bool Success, int StatusCode, string Error, int AvailableSeats) Reserve(string txId, string resourceId, int seats)
    {
        lock (_lock)
        {
            if (seats <= 0)
                return (false, 400, "Seats must be greater than 0.", 0);

            if (!_resources.TryGetValue(resourceId.Trim(), out var course))
                return (false, 404, $"Resource '{resourceId}' does not exist.", 0);

            if (_reservations.ContainsKey(txId))
                return (false, 409, $"Transaction '{txId}' already reserved capacity.", course.AvailableSeats);

            if (course.AvailableSeats < seats)
                return (false, 409, $"Insufficient capacity on '{course.ResourceId}'. Available: {course.AvailableSeats}, Requested: {seats}.", course.AvailableSeats);

            course.AvailableSeats -= seats;
            course.ReservedSeats += seats;
            _reservations[txId] = new ReservationEntry
            {
                TransactionId = txId,
                ResourceId = course.ResourceId,
                Seats = seats,
                Released = false
            };

            return (true, 200, "", course.AvailableSeats);
        }
    }

    public (bool Success, int StatusCode, string Error, int AvailableSeats) Adjust(string txId, string newResourceId, int newSeats)
    {
        lock (_lock)
        {
            if (newSeats <= 0)
                return (false, 400, "Seats must be greater than 0.", 0);

            if (!_reservations.TryGetValue(txId, out var entry) || entry.Released)
                return (false, 404, $"Active reservation for '{txId}' not found.", 0);

            if (!_resources.TryGetValue(newResourceId.Trim(), out var targetCourse))
                return (false, 404, $"Resource '{newResourceId}' does not exist.", 0);

            var oldCourse = _resources[entry.ResourceId];

            if (oldCourse.ResourceId.Equals(targetCourse.ResourceId, StringComparison.OrdinalIgnoreCase))
            {
                int delta = newSeats - entry.Seats;
                if (delta > 0 && targetCourse.AvailableSeats < delta)
                    return (false, 409, $"Insufficient capacity on '{targetCourse.ResourceId}'. Available: {targetCourse.AvailableSeats}, Extra needed: {delta}.", targetCourse.AvailableSeats);

                targetCourse.AvailableSeats -= delta;
                targetCourse.ReservedSeats += delta;
                entry.Seats = newSeats;
                return (true, 200, "", targetCourse.AvailableSeats);
            }
            else
            {
                if (targetCourse.AvailableSeats < newSeats)
                    return (false, 409, $"Insufficient capacity on '{targetCourse.ResourceId}'. Available: {targetCourse.AvailableSeats}, Requested: {newSeats}.", targetCourse.AvailableSeats);

                // Release from old course & reserve on new course atomically
                oldCourse.AvailableSeats += entry.Seats;
                oldCourse.ReservedSeats -= entry.Seats;

                targetCourse.AvailableSeats -= newSeats;
                targetCourse.ReservedSeats += newSeats;

                entry.ResourceId = targetCourse.ResourceId;
                entry.Seats = newSeats;
                return (true, 200, "", targetCourse.AvailableSeats);
            }
        }
    }

    public (bool Success, int StatusCode, string Error, int AvailableSeats) Release(string txId)
    {
        lock (_lock)
        {
            if (!_reservations.TryGetValue(txId, out var entry))
                return (false, 404, $"Reservation for '{txId}' not found.", 0);

            if (entry.Released)
                return (false, 409, $"Duplicate release prevented for '{txId}'.", 0);

            var course = _resources[entry.ResourceId];
            course.AvailableSeats += entry.Seats;
            course.ReservedSeats -= entry.Seats;
            entry.Released = true;

            return (true, 200, "", course.AvailableSeats);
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
}