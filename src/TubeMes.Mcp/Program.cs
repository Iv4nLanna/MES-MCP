using Microsoft.Extensions.Options;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using TubeMes.Mcp;

// Two ways to run the same tools:
//   default  : Streamable HTTP on /mcp (docker compose, Claude Code, MCP Inspector)
//   --stdio  : stdio transport (Claude Desktop launching the server as a process)
if (args.Contains("--stdio"))
{
    var host = Host.CreateApplicationBuilder(args);
    // stdout carries the MCP protocol, so every log line must go to stderr.
    host.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
    McpSetup.AddMes(host.Services, host.Configuration);
    host.Services.AddMcpServer(McpSetup.ServerInfo).WithStdioServerTransport().WithTools<MesTools>();
    await host.Build().RunAsync();
    return;
}

var builder = WebApplication.CreateBuilder(args);
McpSetup.AddMes(builder.Services, builder.Configuration);
builder.Services.AddMcpServer(McpSetup.ServerInfo).WithHttpTransport().WithTools<MesTools>();

var app = builder.Build();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapMcp("/mcp");
app.Run();


public static class McpSetup
{
    public static void AddMes(IServiceCollection services, IConfiguration config)
    {
        // Tracing: MCP request -> tool call (the SDK's own spans) -> HTTP call to the MES API, which continues the trace.
        if (!string.IsNullOrWhiteSpace(config["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            services.AddOpenTelemetry()
                .ConfigureResource(r => r.AddService(config["OTEL_SERVICE_NAME"] ?? "tube-mes-mcp"))
                .WithTracing(t => t
                    .AddSource("Experimental.ModelContextProtocol")
                    .AddAspNetCoreInstrumentation(o => o.Filter = ctx => ctx.Request.Path.StartsWithSegments("/mcp"))
                    .AddHttpClientInstrumentation()
                    .AddOtlpExporter());
        }
        services.Configure<MesOptions>(config.GetSection("Mes"));
        services.AddHttpClient<MesClient>((sp, http) =>
        {
            var o = sp.GetRequiredService<IOptions<MesOptions>>().Value;
            if (string.IsNullOrWhiteSpace(o.ApiKey)) throw new InvalidOperationException("Mes:ApiKey (env Mes__ApiKey) is not set.");
            http.BaseAddress = new Uri(o.ApiUrl);
            http.Timeout = TimeSpan.FromSeconds(30);
            http.DefaultRequestHeaders.Add("X-Api-Key", o.ApiKey);
        });
    }

    public static void ServerInfo(ModelContextProtocol.Server.McpServerOptions o)
    {
        o.ServerInfo = new() { Name = "tube-mes", Version = "1.0.0", Title = "Demo tube mill MES (fictional)" };
        o.ServerInstructions =
            "Tools for a fictional tube mill with three machines (FORM-01 forming, WELD-01 welding, CUT-01 cut-off). " +
            "All times are UTC and relative to the plant clock: call get_plant_clock before using 'today' or 'yesterday'. " +
            "To explain an OEE drop, compare get_oee with the previous period, look at availability/performance/quality, " +
            "then use get_top_downtime_causes, get_oee with granularity=shift or hour, or get_machine_timeline. " +
            "For quality questions use get_spc_chart; for coil/lot/order genealogy use trace_material; for a shift handover use get_shift_report; to stop a suspect lot from shipping use propose_lot_hold; for how-to questions use search_procedures and cite the SOP section. " +
            "Writes are two steps: propose_* returns a preview and changes nothing; a human approves in the MES; then apply_change. " +
            "Never claim a change was made unless apply_change returned applied=true.";
    }
}
