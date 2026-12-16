using System.IdentityModel.Tokens.Jwt;
using System.Text;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Configuration;
using CoreWCF.Description;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using Scm50.Grpc;
using ServiceA.Models;
using ServiceA.Services;
using ServiceA.Soap;
using ServiceA.Swagger;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://0.0.0.0:5001");

// Read runtime secrets & configuration (never committed to Git)
var jwtSecret = Environment.GetEnvironmentVariable("JWT_SECRET");
if (string.IsNullOrWhiteSpace(jwtSecret) || jwtSecret.Length < 32)
{
    throw new InvalidOperationException("JWT_SECRET environment variable must be provided at runtime (minimum 32 characters).");
}
var jwtIssuer = Environment.GetEnvironmentVariable("JWT_ISSUER") ?? "scm-50-auth";
var jwtAudience = Environment.GetEnvironmentVariable("JWT_AUDIENCE") ?? "scm-50-api";
var serviceBUrl = Environment.GetEnvironmentVariable("SERVICE_B_URL") ?? "http://localhost:5002";

// Preserve exact JWT claim names ("sub", "role")
JwtSecurityTokenHandler.DefaultInboundClaimTypeMap.Clear();

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret)),
            ValidateIssuer = true,
            ValidIssuer = jwtIssuer,
            ValidateAudience = true,
            ValidAudience = jwtAudience,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.Zero,
            NameClaimType = "sub",
            RoleClaimType = "role"
        };

        // Allow passing token via Authorization header OR ?access_token= during WebSocket handshake
        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var accessToken = context.Request.Query["access_token"];
                if (!string.IsNullOrEmpty(accessToken) &&
                    context.HttpContext.Request.Path.StartsWithSegments("/ws"))
                {
                    context.Token = accessToken;
                }
                return Task.CompletedTask;
            }
        };
    });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("AdminOnly", policy => policy.RequireRole("Admin"));
});

builder.Services.AddGrpcClient<CapacityGrpcService.CapacityGrpcServiceClient>(options =>
{
    options.Address = new Uri(serviceBUrl);
});
builder.Services.AddSingleton<ICapacityClient, GrpcCapacityClient>();
builder.Services.AddSingleton<WebSocketNotificationManager>();
builder.Services.AddSingleton<EnrolmentService>();

builder.Services.AddServiceModelServices();
builder.Services.AddServiceModelMetadata();
builder.Services.AddSingleton<IServiceBehavior, UseRequestHeadersForMetadataAddressBehavior>();
builder.Services.AddSingleton<AvailabilitySoapService>();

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

    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Enter your signed JWT access token."
    });
    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
            },
            Array.Empty<string>()
        }
    });
});

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI(c =>
{
    c.SwaggerEndpoint("/swagger/v1/swagger.json", "SCM-50 Enrolment API v1");
});

app.UseAuthentication();
app.UseAuthorization();

app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(30)
});

// Protected WebSocket handshake (/ws)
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
}).RequireAuthorization();

// Internal SOAP 1.1 endpoint (accessed internally or via local port-forwarding)
app.UseServiceModel(serviceBuilder =>
{
    serviceBuilder.AddService<AvailabilitySoapService>();
    serviceBuilder.AddServiceEndpoint<AvailabilitySoapService, IAvailabilitySoapService>(
        new BasicHttpBinding(),
        "/soap/availability");

    var metadataBehavior = app.Services.GetRequiredService<ServiceMetadataBehavior>();
    metadataBehavior.HttpGetEnabled = true;
});

// 1. POST - Create Enrolment (Authenticated users & admins)
app.MapPost("/api/enrolments", async (EnrolmentRequest request, EnrolmentService service) =>
{
    var result = await service.CreateAsync(request);
    return result.Success
        ? Results.Created($"/api/enrolments/{result.Data!.Id}", result.Data)
        : Results.Json(new ErrorResponse { Error = result.Error }, statusCode: result.StatusCode);
})
.RequireAuthorization()
.WithName("CreateEnrolment")
.WithTags("Enrolments")
.Produces<Enrolment>(StatusCodes.Status201Created)
.Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
.Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
.Produces<ErrorResponse>(StatusCodes.Status409Conflict);

// 2. GET by ID - Retrieve Enrolment (Authenticated users & admins)
app.MapGet("/api/enrolments/{id}", async (string id, EnrolmentService service) =>
{
    var enrolment = await service.GetByIdAsync(id);
    return enrolment is not null
        ? Results.Ok(enrolment)
        : Results.NotFound(new ErrorResponse { Error = $"Enrolment '{id}' not found." });
})
.RequireAuthorization()
.WithName("GetEnrolmentById")
.WithTags("Enrolments")
.Produces<Enrolment>(StatusCodes.Status200OK)
.Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
.Produces<ErrorResponse>(StatusCodes.Status404NotFound);

// GET all enrolments
app.MapGet("/api/enrolments", async (EnrolmentService service) => Results.Ok(await service.GetAllAsync()))
.RequireAuthorization()
.WithName("GetAllEnrolments")
.WithTags("Enrolments")
.Produces<List<Enrolment>>(StatusCodes.Status200OK);

// 3. PUT - Update Enrolment (Admin ONLY -> 403 for non-admin)
app.MapPut("/api/enrolments/{id}", async (string id, EnrolmentRequest request, EnrolmentService service) =>
{
    var result = await service.UpdateAsync(id, request);
    return result.Success
        ? Results.Ok(result.Data)
        : Results.Json(new ErrorResponse { Error = result.Error }, statusCode: result.StatusCode);
})
.RequireAuthorization("AdminOnly")
.WithName("UpdateEnrolment")
.WithTags("Enrolments")
.Produces<Enrolment>(StatusCodes.Status200OK)
.Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
.Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
.Produces<ErrorResponse>(StatusCodes.Status403Forbidden)
.Produces<ErrorResponse>(StatusCodes.Status404NotFound)
.Produces<ErrorResponse>(StatusCodes.Status409Conflict);

// 4. DELETE - Cancel Enrolment (Admin ONLY -> 403 for non-admin)
app.MapDelete("/api/enrolments/{id}", async (string id, EnrolmentService service) =>
{
    var result = await service.CancelAsync(id);
    return result.Success
        ? Results.Ok(result.Data)
        : Results.Json(new ErrorResponse { Error = result.Error }, statusCode: result.StatusCode);
})
.RequireAuthorization("AdminOnly")
.WithName("CancelEnrolment")
.WithTags("Enrolments")
.Produces<Enrolment>(StatusCodes.Status200OK)
.Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
.Produces<ErrorResponse>(StatusCodes.Status403Forbidden)
.Produces<ErrorResponse>(StatusCodes.Status404NotFound)
.Produces<ErrorResponse>(StatusCodes.Status409Conflict);

// System endpoints
app.MapGet("/api/capacities", async (ICapacityClient client) =>
{
    var caps = await client.GetAllCapacitiesAsync();
    return caps is not null
        ? Results.Ok(caps)
        : Results.Json(new ErrorResponse { Error = "Service B unavailable." }, statusCode: 503);
})
.RequireAuthorization()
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
.RequireAuthorization("AdminOnly")
.WithName("ResetData")
.WithTags("System");

app.Run();