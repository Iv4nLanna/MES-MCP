using Microsoft.AspNetCore.Http.Json;
using Microsoft.EntityFrameworkCore;
using TubeMes.Api;
using TubeMes.Api.Data;
using TubeMes.Domain;
using Npgsql;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Mes")
    ?? throw new InvalidOperationException("ConnectionStrings:Mes is not set (env ConnectionStrings__Mes).");
builder.Services.AddDbContext<MesDb>(o => o.UseNpgsql(connectionString).UseSnakeCaseNamingConvention());
builder.Services.Configure<ApiKeyOptions>(builder.Configuration.GetSection("Mes:Keys"));
builder.Services.Configure<ChangeOptions>(builder.Configuration.GetSection("Mes:Changes"));
builder.Services.Configure<JsonOptions>(o =>
{
    var shared = Json.Options;
    o.SerializerOptions.PropertyNamingPolicy = shared.PropertyNamingPolicy;
    o.SerializerOptions.Encoder = shared.Encoder;
    foreach (var c in shared.Converters) o.SerializerOptions.Converters.Add(c);
});
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<KeyGuard>();
builder.Services.AddSingleton<AiActivity>();
builder.Services.AddScoped<PlantClock>();
builder.Services.AddScoped<Queries>();
builder.Services.AddScoped<ChangeService>();
builder.Services.AddScoped<IngestService>();
builder.Services.AddScoped<Industry>();
builder.Services.AddScoped<Procedures>();
var copilotOptions = builder.Configuration.GetSection("Mes:Copilot").Get<CopilotOptions>() ?? new CopilotOptions();
builder.Services.AddSingleton<ICopilotBackend>(_ => McpCopilotBackend.FromConfig(copilotOptions));
builder.Services.AddSingleton<ShopFloorState>();
builder.Services.AddScoped<ShopFloorWriter>();
builder.Services.Configure<MqttOptions>(builder.Configuration.GetSection("Mes:Mqtt"));
if (!string.IsNullOrWhiteSpace(builder.Configuration["Mes:Mqtt:Host"]))
    builder.Services.AddHostedService<MqttIngestService>();

// Tracing: request -> SQL, and shop-floor batches. Exported only when an OTLP endpoint is configured (Jaeger in docker compose).
if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
{
    builder.Services.AddOpenTelemetry()
        .ConfigureResource(r => r.AddService(builder.Configuration["OTEL_SERVICE_NAME"] ?? "tube-mes-api"))
        .WithTracing(t => t
            // The dashboard polls every few seconds; leave its requests out so the traces show what clients like the MCP server do.
            .AddAspNetCoreInstrumentation(o => o.Filter = ctx => ctx.Request.Path.StartsWithSegments("/api") && !ctx.Request.Headers.ContainsKey("X-Dashboard"))
            .AddHttpClientInstrumentation()
            .AddNpgsql()
            .AddSource(ShopFloorWriter.Source.Name)
            .AddOtlpExporter());
}

var app = builder.Build();

await Database.EnsureCreatedWithRetryAsync(app.Services, app.Logger);
using (var scope = app.Services.CreateScope())
    await scope.ServiceProvider.GetRequiredService<Procedures>().EnsureLoadedAsync();

// Hosted demo: one container + a database, no simulator job and no broker. Loads the seeded history if the database is empty.
if (app.Configuration.GetValue<bool>("Mes:Demo:SeedOnStart"))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<MesDb>();
    if (!await db.Plant.AnyAsync() && !await db.Machines.AnyAsync())
    {
        var seedValue = app.Configuration.GetValue<int?>("Mes:Demo:Seed") ?? 42;
        var dataset = TubeMes.Simulator.Generator.Generate(new TubeMes.Simulator.SimulatorOptions { Seed = seedValue });
        await scope.ServiceProvider.GetRequiredService<IngestService>().IngestAsync(dataset, "demo seed on start", CancellationToken.None);
        app.Logger.LogInformation("Loaded the simulated history (seed {Seed}) on start", seedValue);
    }
}

// Remember which reads and proposals came from the AI, so the dashboard can show where it is looking.
// Outside the error handler, so a refused call is seen with its real status.
app.Use(async (ctx, next) => { await next(ctx); if (ctx.Request.Path.StartsWithSegments("/api")) app.Services.GetRequiredService<AiActivity>().Record(ctx); });

// Every error leaves as the same JSON shape (see Errors.cs).
app.Use(async (ctx, next) =>
{
    try { await next(); }
    catch (ApiException ex)
    {
        ctx.Response.StatusCode = ex.Status;
        await ctx.Response.WriteAsJsonAsync(ex.Error, Json.Options);
    }
    catch (BadHttpRequestException ex)
    {
        ctx.Response.StatusCode = 400;
        await ctx.Response.WriteAsJsonAsync(new ApiError("BAD_REQUEST", ex.Message, Hint: "Check parameter names and types."), Json.Options);
    }
    catch (Exception ex) when (!ctx.Response.HasStarted)
    {
        app.Logger.LogError(ex, "Unhandled error");
        ctx.Response.StatusCode = 500;
        await ctx.Response.WriteAsJsonAsync(new ApiError("INTERNAL_ERROR", "Unexpected server error."), Json.Options);
    }
});

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

var api = app.MapGroup("/api");

// ---- reads (no key: the data is fictional and read-only) ----
api.MapGet("/clock", async (PlantClock c, CancellationToken ct) => Results.Ok(PlantClock.Describe(await c.GetAsync(ct))));
api.MapGet("/machines", async (string? machine_code, Queries q, CancellationToken ct) => Results.Ok(await q.MachineStatusAsync(machine_code, ct)));
api.MapGet("/orders", async (string? status, int? limit, Queries q, CancellationToken ct) => Results.Ok(await q.OrdersAsync(status, limit, ct)));
api.MapGet("/oee", async (string? machine_code, string? from, string? to, string? granularity, Queries q, CancellationToken ct)
    => Results.Ok(await q.OeeAsync(machine_code, from, to, granularity, ct)));
api.MapGet("/downtime/top-causes", async (string? machine_code, string? from, string? to, int? top, bool? include_planned, Queries q, CancellationToken ct)
    => Results.Ok(await q.TopCausesAsync(machine_code, from, to, top, include_planned ?? false, ct)));
api.MapGet("/downtime/events", async (string? machine_code, string? from, string? to, bool? unclassified_only, int? limit, Queries q, CancellationToken ct)
    => Results.Ok(await q.DowntimeEventsAsync(machine_code, from, to, unclassified_only ?? false, limit, ct)));
api.MapGet("/downtime/reasons", async (string? machine_code, Queries q, CancellationToken ct) => Results.Ok(await q.ReasonsAsync(machine_code, ct)));
api.MapGet("/timeline", async (string? machine_code, string? from, string? to, Industry s, CancellationToken ct) => Results.Ok(await s.TimelineAsync(machine_code, from, to, ct)));
api.MapGet("/shift-report", async (string? date, string? shift, Industry s, CancellationToken ct) => Results.Ok(await s.ShiftReportAsync(date, shift, ct)));
api.MapGet("/spc", async (string? machine_code, string? characteristic, string? from, string? to, Industry s, CancellationToken ct) => Results.Ok(await s.SpcAsync(machine_code, characteristic, from, to, ct)));
api.MapGet("/trace", async (string? order_code, string? coil_id, string? lot_code, Industry s, CancellationToken ct) => Results.Ok(await s.TraceAsync(order_code, coil_id, lot_code, ct)));
api.MapGet("/changes", async (string? status, int? limit, ChangeService s, CancellationToken ct) => Results.Ok(await s.ListAsync(status, limit, ct)));
api.MapGet("/changes/{id:guid}", async (Guid id, ChangeService s, CancellationToken ct) => Results.Ok(await s.GetAsync(id, ct)));
api.MapGet("/procedures", () => Results.Ok(new { procedures = Procedures.List() }));
api.MapGet("/procedures/search", async (string? q, int? top, Procedures p, CancellationToken ct) => Results.Ok(await p.SearchAsync(q, top, ct)));
CopilotEndpoint.Map(api);
api.MapGet("/activity", (long? after, AiActivity a) => Results.Ok(a.Since(after)));
api.MapGet("/audit", async (int? limit, ChangeService s, CancellationToken ct) => Results.Ok(await s.AuditAsync(limit, ct)));

// ---- step 1: propose (mcp key) ----
api.MapPost("/changes/downtime-reason", async (DowntimeReasonProposal body, HttpContext ctx, KeyGuard g, ChangeService s, CancellationToken ct)
    => Results.Json(await s.ProposeDowntimeReasonAsync(body, g.Require(ctx, Role.Mcp), ct), Json.Options, statusCode: 201));
api.MapPost("/changes/order-priority", async (OrderPriorityProposal body, HttpContext ctx, KeyGuard g, ChangeService s, CancellationToken ct)
    => Results.Json(await s.ProposeOrderPriorityAsync(body, g.Require(ctx, Role.Mcp), ct), Json.Options, statusCode: 201));

api.MapPost("/changes/lot-hold", async (LotHoldProposal body, HttpContext ctx, KeyGuard g, ChangeService s, CancellationToken ct)
    => Results.Json(await s.ProposeLotHoldAsync(body, g.Require(ctx, Role.Mcp), ct), Json.Options, statusCode: 201));

// ---- human decision (approver key only) ----
api.MapPost("/changes/{id:guid}/approve", async (Guid id, Decision? body, HttpContext ctx, KeyGuard g, ChangeService s, CancellationToken ct)
    => Results.Ok(await s.DecideAsync(id, true, body ?? new Decision(null), g.Require(ctx, Role.Approver), ct)));
api.MapPost("/changes/{id:guid}/reject", async (Guid id, Decision? body, HttpContext ctx, KeyGuard g, ChangeService s, CancellationToken ct)
    => Results.Ok(await s.DecideAsync(id, false, body ?? new Decision(null), g.Require(ctx, Role.Approver), ct)));

// ---- step 2: apply (mcp key) ----
api.MapPost("/changes/{id:guid}/apply", async (Guid id, HttpContext ctx, KeyGuard g, ChangeService s, CancellationToken ct)
    => Results.Ok(await s.ApplyAsync(id, g.Require(ctx, Role.Mcp), ct)));

// ---- simulator ingest (ingest key) ----
api.MapPost("/ingest", async (HttpContext ctx, KeyGuard g, IngestService s, CancellationToken ct) =>
{
    var actor = g.Require(ctx, Role.Ingest);
    var ds = await ctx.Request.ReadFromJsonAsync<SimulationDataset>(Json.Options, ct)
        ?? throw ApiException.BadRequest("INVALID_DATASET", "Empty body.");
    return Results.Ok(await s.IngestAsync(ds, actor, ct));
});

api.MapPost("/ingest/master", async (HttpContext ctx, KeyGuard g, IngestService s, CancellationToken ct) =>
{
    g.Require(ctx, Role.Ingest);
    var m = await ctx.Request.ReadFromJsonAsync<ShopFloor.MasterData>(Json.Options, ct)
        ?? throw ApiException.BadRequest("INVALID_DATASET", "Empty body.");
    return Results.Ok(await s.IngestMasterAsync(m, ct));
});
api.MapGet("/ingest/status", (HttpContext ctx, KeyGuard g, ShopFloorState st) =>
{
    g.Require(ctx, Role.Ingest);
    return Results.Ok(new
    {
        mqtt_enabled = st.Enabled, connected = st.Connected, subscribed = st.Subscribed, history_loaded = st.HistoryLoaded,
        messages_received = st.Received, messages_applied = st.Applied, waiting = st.Waiting, last_error = st.LastError,
    });
});

app.Run();


static class Database
{
    public static async Task EnsureCreatedWithRetryAsync(IServiceProvider services, ILogger logger)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var scope = services.CreateScope();
                await scope.ServiceProvider.GetRequiredService<MesDb>().Database.EnsureCreatedAsync();
                return;
            }
            catch (Exception ex) when (attempt < 30)
            {
                logger.LogWarning("Database not ready (attempt {Attempt}): {Message}", attempt, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(2));
            }
        }
    }
}
