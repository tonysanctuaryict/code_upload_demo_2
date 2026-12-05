using MyDebit.Application;
using MyDebit.Infrastructure;
using MyDebit.Infrastructure.Data;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.RateLimiting;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using System.Text.Json;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);

// Controllers
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo
    {
        Title       = "MyDebit Gateway API",
        Version     = "v1",
        Description = "Payment gateway API. Authentication uses HMAC-SHA256 checksum — " +
                      "pass the computed signature in the request body `checksum` field. " +
                      "No JWT is required."
    });

    // Merchant checksum header (informational — actual checksum is in the request body)
    c.AddSecurityDefinition("Checksum", new Microsoft.OpenApi.Models.OpenApiSecurityScheme
    {
        Name        = "X-Merchant-Code",
        Type        = Microsoft.OpenApi.Models.SecuritySchemeType.ApiKey,
        In          = Microsoft.OpenApi.Models.ParameterLocation.Header,
        Description = "Your MerchantCode issued by MyDebit. " +
                      "The HMAC-SHA256 checksum must be included in the request body `checksum` field."
    });

    c.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement
    {
        {
            new Microsoft.OpenApi.Models.OpenApiSecurityScheme
            {
                Reference = new Microsoft.OpenApi.Models.OpenApiReference
                {
                    Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,
                    Id   = "Checksum"
                }
            },
            Array.Empty<string>()
        }
    });

    // Wire XML doc comments
    var xmlFile = $"{System.Reflection.Assembly.GetExecutingAssembly().GetName().Name}.xml";
    var xmlPath = System.IO.Path.Combine(AppContext.BaseDirectory, xmlFile);
    if (System.IO.File.Exists(xmlPath))
        c.IncludeXmlComments(xmlPath);
});

// No JWT — merchant authentication is via HMAC-SHA256 checksum per request.
// IP whitelist will be added as middleware (Phase Pending).

// Infrastructure (DB, Kafka, Repositories, Services)
builder.Services.AddInfrastructureServices(builder.Configuration);

// Application (Handlers)
builder.Services.AddApplicationServices();

// ── OpenTelemetry tracing ────────────────────────────────────────────────────
var otlpEndpoint = builder.Configuration["OpenTelemetry:Endpoint"];
builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService("MyDebit.Api"))
    .WithTracing(t =>
    {
        t.AddAspNetCoreInstrumentation()
         .AddHttpClientInstrumentation();

        if (!string.IsNullOrWhiteSpace(otlpEndpoint))
            t.AddOtlpExporter(o => o.Endpoint = new Uri(otlpEndpoint));
        else
            t.AddConsoleExporter();
    });

// ── Rate Limiting ────────────────────────────────────────────────────────────
builder.Services.AddRateLimiter(opts =>
{
    // Global: 200 requests / minute per IP
    opts.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: ctx.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit          = 200,
                Window               = TimeSpan.FromMinutes(1),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit           = 0
            }));

    // Stricter policy for payment endpoints: 30 req / minute per IP
    opts.AddFixedWindowLimiter("payments", o =>
    {
        o.PermitLimit          = 30;
        o.Window               = TimeSpan.FromMinutes(1);
        o.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
        o.QueueLimit           = 0;
    });

    opts.OnRejected = async (ctx, ct) =>
    {
        ctx.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        ctx.HttpContext.Response.ContentType = "application/json";
        var body = JsonSerializer.Serialize(new
        {
            result = "ERROR",
            response = new { gatewayCode = "RATE_LIMIT_EXCEEDED", gatewayRecommendation = "WAIT_AND_RETRY" },
            error   = new { code = "RATE_LIMIT_EXCEEDED", description = "Too many requests. Please slow down and retry." }
        });
        await ctx.HttpContext.Response.WriteAsync(body, ct);
    };
});

// ── Health Checks ─────────────────────────────────────────────────────────────
builder.Services.AddHealthChecks()
    .AddCheck<MySqlHealthCheck>("mysql", tags: ["ready"]);

var app = builder.Build();

// Swagger available in all environments (restrict per environment if needed)
app.UseSwagger();
app.UseSwaggerUI(c =>
{
    c.SwaggerEndpoint("/swagger/v1/swagger.json", "MyDebit Gateway API v1");
    c.RoutePrefix       = "swagger";
    c.DocumentTitle     = "MyDebit Gateway API";
    c.DisplayRequestDuration();
});

app.UseRateLimiter();

// Health check endpoints
app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => true });
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = hc => hc.Tags.Contains("ready"),
    ResponseWriter = async (ctx, report) =>
    {
        ctx.Response.ContentType = "application/json";
        var result = JsonSerializer.Serialize(new
        {
            status  = report.Status.ToString(),
            checks  = report.Entries.Select(e => new { name = e.Key, status = e.Value.Status.ToString(), error = e.Value.Exception?.Message }),
            elapsed = report.TotalDuration.TotalMilliseconds
        });
        await ctx.Response.WriteAsync(result);
    }
});
app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = _ => false   // liveness: no checks, just returns 200
});

app.MapControllers();

app.Run();
