using System.ComponentModel.DataAnnotations;

namespace ServiceA.Models;

public class Enrolment
{
    public string Id { get; set; } = "";
    public string TeamId { get; set; } = "";
    public string ResourceId { get; set; } = "";
    public int Seats { get; set; }
    public string Status { get; set; } = "Active"; // Active | Cancelled
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class EnrolmentRequest
{
    [Required]
    public string TeamId { get; set; } = "";

    [Required]
    public string ResourceId { get; set; } = "";

    [Range(1, 5, ErrorMessage = "Seats per enrolment must be between 1 and 5.")]
    public int Seats { get; set; }
}

public class ErrorResponse
{
    public string Error { get; set; } = "";
}

public class CourseCapacityDto
{
    public string ResourceId { get; set; } = "";
    public string CourseName { get; set; } = "";
    public int InitialCapacity { get; set; }
    public int AvailableSeats { get; set; }
    public int ReservedSeats { get; set; }
}