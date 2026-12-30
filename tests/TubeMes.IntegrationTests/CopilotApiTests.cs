using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using TubeMes.Agent;
using TubeMes.Api;
using TubeMes.Mcp;
using TubeMes.Tests.Shared;

namespace TubeMes.IntegrationTests;

/// <summary>
/// The operator assistant end to end, with a scripted model instead of Claude: dashboard endpoint → assistant → real MCP server →
/// real MES (own database). Also the no-key mode, where the same endpoint answers with procedure search only.
/// </summary>
public sealed class CopilotApiTests(MesFixture f) : IClassFixture<MesFixture>, IAsyncLifetime
{
    private WebApplication _mcp = null!;
    private HttpClient _mcpHttp = null!;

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
        _mcpHttp = _mcp.GetTestClient();
    }

    public async Task DisposeAsync() => await _mcp.DisposeAsync();

    private Task<McpClient> Connect(CancellationToken ct) => McpClient.CreateAsync(
        new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(_mcpHttp.BaseAddress!, "/mcp"), Name = Copilot.ClientName }, _mcpHttp, null, false),
        new McpClientOptions { ClientInfo = new() { Name = Copilot.ClientName, Version = "1" } }, cancellationToken: ct);

    private HttpClient ApiWith(ICopilotBackend backend) =>
        f.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton(backend))).CreateClient();

    private static object Ask(string text) => new { messages = new[] { new { role = "user", text } } };

    [Fact]
    public async Task Without_a_model_it_says_so_and_searches_the_procedures()
    {
        using var api = ApiWith(new McpCopilotBackend(Connect, null, null, 8));
        var status = await api.GetFromJsonAsync<JsonElement>("/api/copilot/status");
        Assert.False(status.GetProperty("ai").GetBoolean());
        Assert.Equal("search", status.GetProperty("mode").GetString());

        var res = await api.PostAsJsonAsync("/api/copilot/chat", Ask("How do I change the coil at the forming entry?"));
        var body = await MesFixture.ReadJson(res);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("search", body.GetProperty("mode").GetString());
        Assert.StartsWith("These procedure sections", body.GetProperty("answer").GetString());
        Assert.Equal("SOP-01", body.GetProperty("citations")[0].GetProperty("sop_id").GetString());
    }

    [Fact]
    public async Task With_a_model_it_answers_from_mcp_cites_the_sop_and_can_only_propose()
    {
        var model = new ScriptedModel(
            [("search_procedures", new { query = "impeder overheating restart" }), ("get_machine_status", new { machine_code = "WELD-01" })],
            [("propose_downtime_reason", new { event_id = 479, reason_code = "IMPEDER_FAILURE", note = "Operator reports an overheated impeder." })],
            [("apply_change", new { change_id = "00000000-0000-0000-0000-000000000000" })],
            [])
        {
            FinalText = "WELD-01 has been stopped since 09:48 UTC. Replace the impeder and restart with the cooling water first [SOP-02 §4]. " +
                        "I proposed IMPEDER_FAILURE as the stop reason; a supervisor must approve it in the Approvals tab.",
        };
        using var api = ApiWith(new McpCopilotBackend(Connect, () => model, "scripted", 8));
        Assert.True((await api.GetFromJsonAsync<JsonElement>("/api/copilot/status")).GetProperty("ai").GetBoolean());

        var res = await api.PostAsJsonAsync("/api/copilot/chat", Ask("The welder impeder overheated. What do I do, and can you record the stop?"));
        var body = await MesFixture.ReadJson(res);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("ai", body.GetProperty("mode").GetString());
        Assert.Equal("SOP-02 §4", Assert.Single(body.GetProperty("citations").EnumerateArray()).GetProperty("ref").GetString());
        var tools = body.GetProperty("tools_used").EnumerateArray().Select(t => t.GetString()).ToList();
        Assert.Equal(["search_procedures", "get_machine_status", "propose_downtime_reason", "apply_change (refused)"], tools);
        var changeId = Assert.Single(body.GetProperty("proposals").EnumerateArray()).GetString();

        // It went through MCP with the assistant's own name, and it is only a proposal.
        using var mes = f.Client();
        var change = await mes.GetFromJsonAsync<JsonElement>($"/api/changes/{changeId}");
        Assert.Equal("PENDING", change.GetProperty("status").GetString());
        Assert.Equal("ai-agent via mcp (operator-copilot)", change.GetProperty("requested_by").GetString());
        var weld = await mes.GetFromJsonAsync<JsonElement>("/api/machines?machine_code=WELD-01");
        Assert.Equal(JsonValueKind.Null, weld.GetProperty("machines")[0].GetProperty("open_downtime").GetProperty("reason_code").ValueKind);
    }

    [Fact]
    public async Task Rejects_bad_conversations()
    {
        using var api = ApiWith(new McpCopilotBackend(Connect, null, null, 8));
        var empty = await api.PostAsJsonAsync("/api/copilot/chat", new { messages = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        var tooLong = await api.PostAsJsonAsync("/api/copilot/chat", Ask(new string('a', 601)));
        Assert.Equal("INVALID_MESSAGES", (await MesFixture.ReadJson(tooLong)).GetProperty("error_code").GetString());
    }
}
