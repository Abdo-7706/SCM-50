using Grpc.Core;
using Scm50.Grpc;
using ServiceA.Models;

namespace ServiceA.Services;

public interface ICapacityClient
{
    Task<(bool Success, int StatusCode, string Error, int AvailableSeats)> ReserveAsync(string txId, string resourceId, int seats);
    Task<(bool Success, int StatusCode, string Error, int AvailableSeats)> AdjustAsync(string txId, string newResourceId, int newSeats);
    Task<(bool Success, int StatusCode, string Error, int AvailableSeats)> ReleaseAsync(string txId);
    Task<List<CourseCapacityDto>?> GetAllCapacitiesAsync();
    Task<(bool Found, CourseCapacityDto? Data, string Error)> GetCapacityByIdAsync(string resourceId);
    Task<bool> ResetAsync();
}

public class GrpcCapacityClient : ICapacityClient
{
    private readonly CapacityGrpcService.CapacityGrpcServiceClient _grpc;

    public GrpcCapacityClient(CapacityGrpcService.CapacityGrpcServiceClient grpc)
    {
        _grpc = grpc;
    }

    public async Task<(bool Success, int StatusCode, string Error, int AvailableSeats)> ReserveAsync(string txId, string resourceId, int seats)
    {
        try
        {
            var reply = await _grpc.ReserveAsync(new ReserveRequest
            {
                TransactionId = txId,
                ResourceId = resourceId,
                Seats = seats
            }, deadline: DateTime.UtcNow.AddSeconds(5));

            return (reply.Success, reply.StatusCode, reply.Error, reply.AvailableSeats);
        }
        catch (RpcException ex)
        {
            return (false, 503, $"SeatCapacityService (gRPC) failure: {ex.Status.Detail}", 0);
        }
    }

    public async Task<(bool Success, int StatusCode, string Error, int AvailableSeats)> AdjustAsync(string txId, string newResourceId, int newSeats)
    {
        try
        {
            var reply = await _grpc.AdjustAsync(new AdjustRequest
            {
                TransactionId = txId,
                NewResourceId = newResourceId,
                NewSeats = newSeats
            }, deadline: DateTime.UtcNow.AddSeconds(5));

            return (reply.Success, reply.StatusCode, reply.Error, reply.AvailableSeats);
        }
        catch (RpcException ex)
        {
            return (false, 503, $"SeatCapacityService (gRPC) failure: {ex.Status.Detail}", 0);
        }
    }

    public async Task<(bool Success, int StatusCode, string Error, int AvailableSeats)> ReleaseAsync(string txId)
    {
        try
        {
            var reply = await _grpc.ReleaseAsync(new ReleaseRequest
            {
                TransactionId = txId
            }, deadline: DateTime.UtcNow.AddSeconds(5));

            return (reply.Success, reply.StatusCode, reply.Error, reply.AvailableSeats);
        }
        catch (RpcException ex)
        {
            return (false, 503, $"SeatCapacityService (gRPC) failure: {ex.Status.Detail}", 0);
        }
    }

    public async Task<List<CourseCapacityDto>?> GetAllCapacitiesAsync()
    {
        try
        {
            var reply = await _grpc.GetAllCapacitiesAsync(new EmptyRequest(), deadline: DateTime.UtcNow.AddSeconds(5));
            return reply.Items.Select(i => new CourseCapacityDto
            {
                ResourceId = i.ResourceId,
                CourseName = i.CourseName,
                InitialCapacity = i.InitialCapacity,
                AvailableSeats = i.AvailableSeats,
                ReservedSeats = i.ReservedSeats
            }).ToList();
        }
        catch
        {
            return null;
        }
    }

    public async Task<(bool Found, CourseCapacityDto? Data, string Error)> GetCapacityByIdAsync(string resourceId)
    {
        try
        {
            var reply = await _grpc.GetCapacityAsync(new GetCapacityRequest { ResourceId = resourceId }, deadline: DateTime.UtcNow.AddSeconds(5));
            if (!reply.Found)
                return (false, null, reply.Error);

            return (true, new CourseCapacityDto
            {
                ResourceId = reply.ResourceId,
                CourseName = reply.CourseName,
                InitialCapacity = reply.InitialCapacity,
                AvailableSeats = reply.AvailableSeats,
                ReservedSeats = reply.ReservedSeats
            }, "");
        }
        catch (RpcException ex)
        {
            return (false, null, $"SeatCapacityService (gRPC) failure: {ex.Status.Detail}");
        }
    }

    public async Task<bool> ResetAsync()
    {
        try
        {
            var reply = await _grpc.ResetAsync(new EmptyRequest(), deadline: DateTime.UtcNow.AddSeconds(5));
            return reply.Success;
        }
        catch
        {
            return false;
        }
    }
}