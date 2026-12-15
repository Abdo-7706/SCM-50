using Grpc.Core;
using Scm50.Grpc;

namespace ServiceB.Services;

public class CapacityGrpcServiceImpl : CapacityGrpcService.CapacityGrpcServiceBase
{
    private readonly CapacityStore _store;

    public CapacityGrpcServiceImpl(CapacityStore store)
    {
        _store = store;
    }

    public override Task<CapacityListResponse> GetAllCapacities(EmptyRequest request, ServerCallContext context)
    {
        var response = new CapacityListResponse();
        foreach (var item in _store.GetAll())
        {
            response.Items.Add(MapToReply(item));
        }
        return Task.FromResult(response);
    }

    public override Task<CourseCapacityReply> GetCapacity(GetCapacityRequest request, ServerCallContext context)
    {
        var item = _store.GetById(request.ResourceId);
        if (item is null)
        {
            return Task.FromResult(new CourseCapacityReply
            {
                Found = false,
                ResourceId = request.ResourceId,
                Error = $"Resource '{request.ResourceId}' not found."
            });
        }
        return Task.FromResult(MapToReply(item));
    }

    public override Task<CapacityMutationReply> Reserve(ReserveRequest request, ServerCallContext context)
    {
        var res = _store.Reserve(request.TransactionId, request.ResourceId, request.Seats);
        return Task.FromResult(new CapacityMutationReply
        {
            Success = res.Success,
            StatusCode = res.StatusCode,
            Error = res.Error,
            AvailableSeats = res.AvailableSeats
        });
    }

    public override Task<CapacityMutationReply> Adjust(AdjustRequest request, ServerCallContext context)
    {
        var res = _store.Adjust(request.TransactionId, request.NewResourceId, request.NewSeats);
        return Task.FromResult(new CapacityMutationReply
        {
            Success = res.Success,
            StatusCode = res.StatusCode,
            Error = res.Error,
            AvailableSeats = res.AvailableSeats
        });
    }

    public override Task<CapacityMutationReply> Release(ReleaseRequest request, ServerCallContext context)
    {
        var res = _store.Release(request.TransactionId);
        return Task.FromResult(new CapacityMutationReply
        {
            Success = res.Success,
            StatusCode = res.StatusCode,
            Error = res.Error,
            AvailableSeats = res.AvailableSeats
        });
    }

    public override Task<ResetReply> Reset(EmptyRequest request, ServerCallContext context)
    {
        _store.Reset();
        var reply = new ResetReply { Success = true };
        foreach (var item in _store.GetAll())
        {
            reply.Items.Add(MapToReply(item));
        }
        return Task.FromResult(reply);
    }

    private static CourseCapacityReply MapToReply(CourseCapacity c) => new()
    {
        Found = true,
        ResourceId = c.ResourceId,
        CourseName = c.CourseName,
        InitialCapacity = c.InitialCapacity,
        AvailableSeats = c.AvailableSeats,
        ReservedSeats = c.ReservedSeats
    };
}