using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);

// Listen on port 9999 only
builder.WebHost.UseUrls("http://localhost:9999");

var app = builder.Build();

// ── Callback endpoint ─────────────────────────────────────────────────────────
// This is the URL configured as WebhookUrl in the merchants table:
//   http://localhost:9999/call-back

app.MapPost("/call-back", async (HttpRequest request) =>
{
    using var reader = new StreamReader(request.Body);
    var rawBody = await reader.ReadToEndAsync();

    // Pretty-print to console so the developer can see exactly what was received
    try
    {
        var doc = JsonDocument.Parse(rawBody);
        var pretty = JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true });

        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("\n╔══════════════════════════════════════════════════╗");
        Console.WriteLine("║  [MerchantSim] Webhook callback received         ║");
        Console.WriteLine("╚══════════════════════════════════════════════════╝");
        Console.ResetColor();
        Console.WriteLine(pretty);
        Console.WriteLine();
    }
    catch
    {
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine($"[MerchantSim] Received non-JSON body: {rawBody}");
        Console.ResetColor();
    }

    // Always return 200 so WebhookDeliveryWorker considers delivery successful
    return Results.Ok(new { received = true, timestamp = DateTime.UtcNow });
});

// ── Health ────────────────────────────────────────────────────────────────────
app.MapGet("/health", () => Results.Ok(new { status = "UP", service = "MerchantSimulator" }));

Console.ForegroundColor = ConsoleColor.Cyan;
Console.WriteLine("╔══════════════════════════════════════════════════╗");
Console.WriteLine("║  MyDebit Merchant Simulator                      ║");
Console.WriteLine("║  Webhook endpoint: POST http://localhost:9999/call-back ║");
Console.WriteLine("╚══════════════════════════════════════════════════╝");
Console.ResetColor();

app.Run();
