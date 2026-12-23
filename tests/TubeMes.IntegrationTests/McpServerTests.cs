using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using TubeMes.Mcp;

namespace TubeMes.IntegrationTests;

/// <summary>Runs the real MCP server (HTTP transport) in memory, pointed at the in-memory MES API, and talks to it with the SDK's McpClient.</summary>
[Collection("mes")]
public class McpServerTests(MesFixture f) : IAsyncLifetime
{
    private WebApplication _mcp = null!;
    private McpClient _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddHttpClient<MesClient>(http =>
            {
                http.BaseAddress = f.Api.Server.BaseAddress;
                http.DefaultRequestHeaders.Add("X-Api-Key", MesFixture.McpKey);
            })
            .ConfigurePrimaryHttpMessageHandler(() => f.Api.Server.CreateHandler());
        builder.Services.AddMcpServer(McpSetup.ServerInfo).WithHttpTransport().WithTools<MesTools>();
        _mcp = builder.Build();
        _mcp.MapMcp("/mcp");
        await _mcp.StartAsync();

        var http = _mcp.GetTestClient();
        var transport = new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, "/mcp"), Name = "test" }, http, null, false);
        _client = await McpClient.CreateAsync(transport, new McpClientOptions { ClientInfo = new() { Name = "integration-test", Version = "1" } });
    }

    public async Task DisposeAsync()
    {
        await _client.DisposeAsync();
        await _mcp.DisposeAsync();
    }

    private async Task<(JsonElement Body, bool IsError)> Call(string tool, Dictionary<string, object?> args)
    {
        var r = await _client.CallToolAsync(tool, args);
        var text = r.Content.OfType<TextContentBlock>().Single().Text;
        return (JsonDocument.Parse(text).RootElement.Clone(), r.IsError == true);
    }

    [Fact]
    public async Task Lists_all_tools_with_correct_annotations()
    {
        var tools = await _client.ListToolsAsync();
        var names = tools.Select(t => t.Name).ToHashSet();
        Assert.Equal(17, names.Count);
        foreach (var read in new[] { "get_plant_clock", "get_machine_status", "list_production_orders", "get_oee", "get_top_downtime_causes", "list_downtime_events", "list_downtime_reasons", "get_change_status", "get_machine_timeline", "get_shift_report", "get_spc_chart", "trace_material", "search_procedures" })
            Assert.True(tools.Single(t => t.Name == read).ProtocolTool.Annotations?.ReadOnlyHint, read);
        Assert.True(tools.Single(t => t.Name == "apply_change").ProtocolTool.Annotations?.DestructiveHint);
        Assert.All(tools, t => Assert.False(string.IsNullOrWhiteSpace(t.Description)));
    }

    [Fact]
    public async Task Search_procedures_finds_the_impeder_sop_for_a_plain_question()
    {
        var (body, isError) = await Call("search_procedures", new() { ["query"] = "the welder impeder is overheating, what do I do?" });
        Assert.False(isError);
        var first = body.GetProperty("results")[0];
        Assert.Equal("SOP-02", first.GetProperty("sop_id").GetString());
        Assert.StartsWith("SOP-02 §", first.GetProperty("ref").GetString());

        var (bad, badError) = await Call("search_procedures", new() { ["query"] = "x" });
        Assert.True(badError);
        Assert.Equal("INVALID_QUERY", bad.GetProperty("error_code").GetString());
    }

    [Fact]
    public async Task Answers_why_weld_oee_dropped_yesterday()
    {
        var (clock, _) = await Call("get_plant_clock", []);
        var y = clock.GetProperty("yesterday");
        var from = y.GetProperty("from").GetString();
        var to = y.GetProperty("to").GetString();

        var (oee, err) = await Call("get_oee", new() { ["machine_code"] = "WELD-01", ["from"] = from, ["to"] = to, ["granularity"] = "shift" });
        Assert.False(err);
        var buckets = oee.GetProperty("machines")[0].GetProperty("buckets").EnumerateArray().ToList();
        var worst = buckets.MinBy(b => b.GetProperty("oee").GetProperty("oee").GetDouble());
        Assert.Contains("shift B", worst.GetProperty("label").GetString());

        var (causes, _) = await Call("get_top_downtime_causes", new() { ["machine_code"] = "WELD-01", ["from"] = from, ["to"] = to, ["top"] = 3 });
        Assert.Equal("IMPEDER_FAILURE", causes.GetProperty("causes")[0].GetProperty("reason_code").GetString());
    }

    [Fact]
    public async Task Industry_tools_answer_through_mcp()
    {
        var (report, e1) = await Call("get_shift_report", new() { ["date"] = "2026-01-14", ["shift"] = "B" });
        Assert.False(e1);
        Assert.Equal("B", report.GetProperty("shift").GetString());

        var (spc, e2) = await Call("get_spc_chart", new() { ["from"] = "2026-01-14T10:00:00Z", ["to"] = "2026-01-15T10:00:00Z" });
        Assert.False(e2);
        Assert.False(spc.GetProperty("in_control").GetBoolean());

        var (trace, e3) = await Call("trace_material", new() { ["lot_code"] = "PO-0035" });
        Assert.True(e3);
        Assert.Equal("INVALID_LOT_CODE", trace.GetProperty("error_code").GetString());
    }

    [Fact]
    public async Task Bad_arguments_come_back_as_tool_errors_the_ai_can_fix()
    {
        var (body, isError) = await Call("get_oee", new() { ["machine_code"] = "WELDER", ["from"] = "2026-01-14", ["to"] = "2026-01-15" });
        Assert.True(isError);
        Assert.Equal("UNKNOWN_MACHINE", body.GetProperty("error_code").GetString());
        Assert.Equal(3, body.GetProperty("allowed_values").GetArrayLength());

        var (bad, isError2) = await Call("apply_change", new() { ["change_id"] = "change-1" });
        Assert.True(isError2);
        Assert.Equal("INVALID_CHANGE_ID", bad.GetProperty("error_code").GetString());
    }

    [Fact]
    public async Task Write_through_mcp_is_blocked_until_a_human_approves()
    {
        var eventId = f.Dataset.Downtimes.Where(d => d.ReasonCode is null && d.End is not null && d.MachineCode == "FORM-01").OrderBy(d => d.Id).First().Id;

        var (preview, e1) = await Call("propose_downtime_reason", new() { ["event_id"] = eventId, ["reason_code"] = "STRIP_JAM", ["note"] = "from test" });
        Assert.False(e1);
        var changeId = preview.GetProperty("change_id").GetString();
        Assert.StartsWith("ai-agent via mcp (integration-test)", preview.GetProperty("requested_by").GetString());

        var (blocked, e2) = await Call("apply_change", new() { ["change_id"] = changeId });
        Assert.True(e2);
        Assert.Equal("APPROVAL_REQUIRED", blocked.GetProperty("error_code").GetString());

        // A human approves outside MCP, with the approver key.
        var approver = f.Client(MesFixture.ApproverKey, "supervisor");
        Assert.True((await approver.PostAsJsonAsync($"/api/changes/{changeId}/approve", new { comment = "ok" })).IsSuccessStatusCode);

        var (applied, e3) = await Call("apply_change", new() { ["change_id"] = changeId });
        Assert.False(e3);
        Assert.True(applied.GetProperty("applied").GetBoolean());
        Assert.Equal("STRIP_JAM", applied.GetProperty("after").GetProperty("reason_code").GetString());
    }
}
