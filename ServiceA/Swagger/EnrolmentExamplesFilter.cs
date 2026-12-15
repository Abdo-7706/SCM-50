using Microsoft.OpenApi.Any;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace ServiceA.Swagger;

public class EnrolmentExamplesFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var method = context.ApiDescription.HttpMethod;
        var path = context.ApiDescription.RelativePath ?? "";

        if (!path.StartsWith("api/enrolments", StringComparison.OrdinalIgnoreCase))
            return;

        if (method == "POST" && path == "api/enrolments")
        {
            if (operation.RequestBody?.Content.TryGetValue("application/json", out var reqMedia) == true)
            {
                reqMedia.Example = new OpenApiObject
                {
                    ["teamId"] = new OpenApiString("TEAM-ALPHA"),
                    ["resourceId"] = new OpenApiString("50-R1"),
                    ["seats"] = new OpenApiInteger(3)
                };
            }

            SetResponseExample(operation, "201", SampleEnrolment("Active", 3));
            SetResponseExample(operation, "400", new OpenApiObject
            {
                ["error"] = new OpenApiString("Business rule violation: Seats must be between 1 and 5 per enrolment.")
            });
            SetResponseExample(operation, "409", new OpenApiObject
            {
                ["error"] = new OpenApiString("Team 'TEAM-ALPHA' already has an active enrolment for course '50-R1'.")
            });
        }
        else if (method == "GET" && path == "api/enrolments/{id}")
        {
            SetResponseExample(operation, "200", SampleEnrolment("Active", 3));
            SetResponseExample(operation, "404", new OpenApiObject
            {
                ["error"] = new OpenApiString("Enrolment 'ENR-50-0001' not found.")
            });
        }
        else if (method == "PUT" && path == "api/enrolments/{id}")
        {
            if (operation.RequestBody?.Content.TryGetValue("application/json", out var reqMedia) == true)
            {
                reqMedia.Example = new OpenApiObject
                {
                    ["teamId"] = new OpenApiString("TEAM-ALPHA"),
                    ["resourceId"] = new OpenApiString("50-R1"),
                    ["seats"] = new OpenApiInteger(5)
                };
            }

            SetResponseExample(operation, "200", SampleEnrolment("Active", 5));
            SetResponseExample(operation, "400", new OpenApiObject
            {
                ["error"] = new OpenApiString("Business rule violation: Seats must be between 1 and 5 per enrolment.")
            });
            SetResponseExample(operation, "404", new OpenApiObject
            {
                ["error"] = new OpenApiString("Enrolment 'ENR-50-0001' not found.")
            });
            SetResponseExample(operation, "409", new OpenApiObject
            {
                ["error"] = new OpenApiString("Insufficient capacity on '50-R1'.")
            });
        }
        else if (method == "DELETE" && path == "api/enrolments/{id}")
        {
            SetResponseExample(operation, "200", SampleEnrolment("Cancelled", 5));
            SetResponseExample(operation, "404", new OpenApiObject
            {
                ["error"] = new OpenApiString("Enrolment 'ENR-50-0001' not found.")
            });
            SetResponseExample(operation, "409", new OpenApiObject
            {
                ["error"] = new OpenApiString("Enrolment 'ENR-50-0001' is already cancelled.")
            });
        }
    }

    private static void SetResponseExample(OpenApiOperation op, string statusCode, IOpenApiAny example)
    {
        if (op.Responses.TryGetValue(statusCode, out var response) &&
            response.Content.TryGetValue("application/json", out var media))
        {
            media.Example = example;
        }
    }

    private static OpenApiObject SampleEnrolment(string status, int seats) => new()
    {
        ["id"] = new OpenApiString("ENR-50-0001"),
        ["teamId"] = new OpenApiString("TEAM-ALPHA"),
        ["resourceId"] = new OpenApiString("50-R1"),
        ["seats"] = new OpenApiInteger(seats),
        ["status"] = new OpenApiString(status),
        ["createdAt"] = new OpenApiString("2026-12-15T18:00:00Z"),
        ["updatedAt"] = new OpenApiString("2026-12-15T18:05:00Z")
    };
}