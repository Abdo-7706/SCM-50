using System.Runtime.Serialization;
using CoreWCF;
using ServiceA.Services;

namespace ServiceA.Soap;

[ServiceContract(Namespace = "http://scm50.training/soap")]
public interface IAvailabilitySoapService
{
    [OperationContract(
        Action = "http://scm50.training/soap/GetCourseAvailability",
        ReplyAction = "http://scm50.training/soap/GetCourseAvailabilityResponse")]
    Task<CourseAvailabilitySoapResponse> GetCourseAvailabilityAsync(string resourceId);
}

[DataContract(Namespace = "http://scm50.training/soap")]
public class CourseAvailabilitySoapResponse
{
    [DataMember(Order = 1)]
    public string ResourceId { get; set; } = "";

    [DataMember(Order = 2)]
    public string CourseName { get; set; } = "";

    [DataMember(Order = 3)]
    public int InitialCapacity { get; set; }

    [DataMember(Order = 4)]
    public int AvailableSeats { get; set; }

    [DataMember(Order = 5)]
    public int ReservedSeats { get; set; }
}

public class AvailabilitySoapService : IAvailabilitySoapService
{
    private readonly ICapacityClient _capacityClient;

    public AvailabilitySoapService(ICapacityClient capacityClient)
    {
        _capacityClient = capacityClient;
    }

    public async Task<CourseAvailabilitySoapResponse> GetCourseAvailabilityAsync(string resourceId)
    {
        if (string.IsNullOrWhiteSpace(resourceId))
        {
            throw new FaultException("ResourceId must not be empty.", new FaultCode("Client"));
        }

        var result = await _capacityClient.GetCapacityByIdAsync(resourceId.Trim());

        if (!result.Found || result.Data is null)
        {
            throw new FaultException(
                string.IsNullOrWhiteSpace(result.Error) ? $"Resource '{resourceId}' not found." : result.Error,
                new FaultCode("Client"));
        }

        return new CourseAvailabilitySoapResponse
        {
            ResourceId = result.Data.ResourceId,
            CourseName = result.Data.CourseName,
            InitialCapacity = result.Data.InitialCapacity,
            AvailableSeats = result.Data.AvailableSeats,
            ReservedSeats = result.Data.ReservedSeats
        };
    }
}