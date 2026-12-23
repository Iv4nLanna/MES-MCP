using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using TubeMes.Agent;
using TubeMes.Mcp;
using TubeMes.Tests.Shared;

namespace TubeMes.IntegrationTests;

/// <summary>
/// The alarm agent end to end, with a scripted model instead of Claude: real MES (own database), real MCP server, real tools.
/// Proves where its proposals land and that nothing changes until a person approves.
/// </summary>
public sealed class AlarmAgentTests(MesFixture f) : IClassFixture<MesFixture>, IAsyncLifetime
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
        _client = await McpClient.CreateAsync(
            new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, "/mcp"), Name = AlarmAgent.ClientName }, http, null, false),
            new McpClientOptions { ClientInfo = new() { Name = AlarmAgent.ClientName, Version = "1" } });
    }

    public async Task DisposeAsync()
    {
        await _client.DisposeAsync();
        await _mcp.DisposeAsync();
    }

    private static IAgentModel Script(Alarm a) => a.Kind == AlarmKind.SpcOutOfControl
        ? new ScriptedModel(
            [("get_plant_clock", new { }), ("trace_material", new { lot_code = a.TargetId })],
            [("propose_lot_hold", new { lot_code = a.TargetId, reason = "OD beyond the upper control limit at 09:00 and 09:30 UTC (+0.093, +0.135 mm); inspect before shipping." })],
            [])
        : new ScriptedModel(
            [("list_downtime_reasons", new { machine_code = "WELD-01" })],
            [("propose_downtime_reason", new { event_id = long.Parse(a.TargetId), reason_code = "COOLING_WATER_LOW", note = "Suggested from the last stops; operator to confirm." })],
            []);

    [Fact]
    public async Task Alarms_become_pending_proposals_and_nothing_changes_until_a_person_approves()
    {
        var log = new StringWriter();
        using var mes = f.Client();

        var alarms = await new AlarmDetector(mes).DetectAsync();
        Assert.Contains(alarms, a => a.Kind == AlarmKind.SpcOutOfControl && a.TargetId == "PO-0036-20260115-A");
        Assert.Contains(alarms, a => a.Kind == AlarmKind.UnclassifiedStop && a.TargetId == "479");

        var results = await AlarmAgent.RunOnceAsync(mes, _client, Script, log);
        Assert.All(results, r => Assert.NotNull(r.ChangeId));
        Assert.All(results, r => Assert.Null(r.Error));

        var pending = (await mes.GetFromJsonAsync<JsonElement>("/api/changes?status=pending")).GetProperty("changes").EnumerateArray().ToList();
        var hold = pending.Single(c => c.GetProperty("type").GetString() == "PLACE_LOT_HOLD");
        Assert.Equal("PO-0036-20260115-A", hold.GetProperty("target_id").GetString());
        Assert.Equal("ai-agent via mcp (alarm-agent)", hold.GetProperty("requested_by").GetString());
        Assert.Contains(pending, c => c.GetProperty("type").GetString() == "SET_DOWNTIME_REASON" && c.GetProperty("target_id").GetString() == "479");

        // Nothing changed in the MES.
        var lot = await mes.GetFromJsonAsync<JsonElement>("/api/trace?lot_code=PO-0036-20260115-A");
        Assert.False(lot.GetProperty("on_hold").GetBoolean());
        var weld = (await mes.GetFromJsonAsync<JsonElement>("/api/machines?machine_code=WELD-01")).GetProperty("machines")[0];
        Assert.Equal(JsonValueKind.Null, weld.GetProperty("open_downtime").GetProperty("reason_code").ValueKind);

        // A second pass raises nothing new while the proposals wait.
        var again = await AlarmAgent.RunOnceAsync(mes, _client, Script, log);
        Assert.Empty(again);
        Assert.Equal(pending.Count, (await mes.GetFromJsonAsync<JsonElement>("/api/changes?status=pending")).GetProperty("changes").GetArrayLength());

        // The person approves the hold; apply is a separate step (here done as the MCP client would after approval).
        using var approver = f.Client(MesFixture.ApproverKey, "quality-lead");
        (await approver.PostAsync($"/api/changes/{hold.GetProperty("change_id").GetString()}/approve", null)).EnsureSuccessStatusCode();
        using var ai = f.Client(MesFixture.McpKey, "ai-agent via mcp (alarm-agent)");
        (await ai.PostAsync($"/api/changes/{hold.GetProperty("change_id").GetString()}/apply", null)).EnsureSuccessStatusCode();
        Assert.True((await mes.GetFromJsonAsync<JsonElement>("/api/trace?lot_code=PO-0036-20260115-A")).GetProperty("on_hold").GetBoolean());
    }
}
