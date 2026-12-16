using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Configuration;
using CoreWCF.Description;
using ServiceA.Soap;
using Microsoft.OpenApi.Models;
using Scm50.Grpc;
using ServiceA.Models;
using ServiceA.Services;
using ServiceA.Swagger;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://0.0.0.0:5001");

var serviceBUrl = Environment.GetEnvironmentVariable("SERVICE_B_URL") ?? "http://localhost:5002";

builder.Services.AddGrpcClient<CapacityGrpcService.CapacityGrpcServiceClient>(options =>
{
    options.Address = new Uri(serviceBUrl);
});
builder.Services.AddSingleton<ICapacityClient, GrpcCapacityClient>();

builder.Services.AddSingleton<EnrolmentService>();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "SCM-50 Training Enrolment API (Service A)",
        Version = "v1",
        Description = "Manages training enrolments (1 active enrolment per team per course; max 5 seats per enrolment)."
    });
    options.OperationFilter<EnrolmentExamplesFilter>();
});

builder.Services.AddServiceModelServices();
builder.Services.AddServiceModelMetadata();
builder.Services.AddSingleton<IServiceBehavior, UseRequestHeadersForMetadataAddressBehavior>();
builder.Services.AddSingleton<AvailabilitySoapService>();

builder.Services.AddSingleton<WebSocketNotificationManager>();

var app = builder.Build();

app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(30)
});

app.Map("/ws", async (HttpContext context, WebSocketNotificationManager wsManager) =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new ErrorResponse { Error = "WebSocket connection expected." });
        return;
    }

    using var webSocket = await context.WebSockets.AcceptWebSocketAsync();
    await wsManager.HandleClientAsync(webSocket);
});

app.UseSwagger();
app.UseSwaggerUI(c =>
{
    c.SwaggerEndpoint("/swagger/v1/swagger.json", "SCM-50 Enrolment API v1");
});

app.UseServiceModel(serviceBuilder =>
{
    serviceBuilder.AddService<AvailabilitySoapService>();
    serviceBuilder.AddServiceEndpoint<AvailabilitySoapService, IAvailabilitySoapService>(
        new BasicHttpBinding(BasicHttpSecurityMode.None),
        "/soap/availability");

    var metadataBehavior = app.Services.GetRequiredService<ServiceMetadataBehavior>();
    metadataBehavior.HttpGetEnabled = true;
});

// 1. POST - Create Enrolment
app.MapPost("/api/enrolments", async (EnrolmentRequest request, EnrolmentService service) =>
{
    var result = await service.CreateAsync(request);
    return result.Success
        ? Results.Created($"/api/enrolments/{result.Data!.Id}", result.Data)
        : Results.Json(new ErrorResponse { Error = result.Error }, statusCode: result.StatusCode);
})
.WithName("CreateEnrolment")
.WithTags("Enrolments")
.Produces<Enrolment>(StatusCodes.Status201Created)
.Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
.Produces<ErrorResponse>(StatusCodes.Status409Conflict);

// 2. GET by ID - Retrieve Enrolment
app.MapGet("/api/enrolments/{id}", async (string id, EnrolmentService service) =>
{
    var enrolment = await service.GetByIdAsync(id);
    return enrolment is not null
        ? Results.Ok(enrolment)
        : Results.NotFound(new ErrorResponse { Error = $"Enrolment '{id}' not found." });
})
.WithName("GetEnrolmentById")
.WithTags("Enrolments")
.Produces<Enrolment>(StatusCodes.Status200OK)
.Produces<ErrorResponse>(StatusCodes.Status404NotFound);

// Optional helper: GET all enrolments
app.MapGet("/api/enrolments", async (EnrolmentService service) => Results.Ok(await service.GetAllAsync()))
.WithName("GetAllEnrolments")
.WithTags("Enrolments")
.Produces<List<Enrolment>>(StatusCodes.Status200OK);

// 3. PUT - Update Enrolment
app.MapPut("/api/enrolments/{id}", async (string id, EnrolmentRequest request, EnrolmentService service) =>
{
    var result = await service.UpdateAsync(id, request);
    return result.Success
        ? Results.Ok(result.Data)
        : Results.Json(new ErrorResponse { Error = result.Error }, statusCode: result.StatusCode);
})
.WithName("UpdateEnrolment")
.WithTags("Enrolments")
.Produces<Enrolment>(StatusCodes.Status200OK)
.Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
.Produces<ErrorResponse>(StatusCodes.Status404NotFound)
.Produces<ErrorResponse>(StatusCodes.Status409Conflict);

// 4. DELETE - Cancel Enrolment
app.MapDelete("/api/enrolments/{id}", async (string id, EnrolmentService service) =>
{
    var result = await service.CancelAsync(id);
    return result.Success
        ? Results.Ok(result.Data)
        : Results.Json(new ErrorResponse { Error = result.Error }, statusCode: result.StatusCode);
})
.WithName("CancelEnrolment")
.WithTags("Enrolments")
.Produces<Enrolment>(StatusCodes.Status200OK)
.Produces<ErrorResponse>(StatusCodes.Status404NotFound)
.Produces<ErrorResponse>(StatusCodes.Status409Conflict);

// Helper endpoints: View capacities & Reset initial data
app.MapGet("/api/capacities", async (ICapacityClient client) =>
{
    var caps = await client.GetAllCapacitiesAsync();
    return caps is not null
        ? Results.Ok(caps)
        : Results.Json(new ErrorResponse { Error = "Service B unavailable." }, statusCode: 503);
})
.WithName("GetCapacities")
.WithTags("System")
.Produces<List<CourseCapacityDto>>(StatusCodes.Status200OK);

app.MapPost("/api/reset", async (EnrolmentService service) =>
{
    var ok = await service.ResetAllAsync();
    return ok
        ? Results.Ok(new { message = "All enrolments cleared and capacities reset to initial values (70, 75, 80)." })
        : Results.Json(new ErrorResponse { Error = "Failed to reset Service B." }, statusCode: 503);
})
.WithName("ResetData")
.WithTags("System");

app.Run();