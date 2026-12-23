using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Testcontainers.PostgreSql;

namespace TubeMes.IntegrationTests;

/// <summary>Hosted-demo mode: one API container and a database, no simulator and no broker.</summary>
public sealed class DemoSeedTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _pg = new PostgreSqlBuilder("postgres:17-alpine").Build();
    public Task InitializeAsync() => _pg.StartAsync();
    public Task DisposeAsync() => _pg.DisposeAsync().AsTask();

    private WebApplicationFactory<TubeMes.Api.KeyGuard> Api() => new WebApplicationFactory<TubeMes.Api.KeyGuard>().WithWebHostBuilder(b =>
    {
        b.UseSetting("ConnectionStrings:Mes", _pg.GetConnectionString());
        b.UseSetting("Mes:Keys:Mcp", MesFixture.McpKey);
        b.UseSetting("Mes:Keys:Approver", MesFixture.ApproverKey);
        b.UseSetting("Mes:Keys:Ingest", MesFixture.IngestKey);
        b.UseSetting("Mes:Demo:SeedOnStart", "true");
    });

    [Fact]
    public async Task Seed_on_start_loads_the_history_once_and_survives_a_restart()
    {
        await using (var first = Api())
        {
            var clock = await first.CreateClient().GetFromJsonAsync<JsonElement>("/api/clock");
            Assert.Equal(42, clock.GetProperty("seed").GetInt32());
        }
        await using var second = Api();
        var orders = await second.CreateClient().GetFromJsonAsync<JsonElement>("/api/orders?limit=100");
        var count = orders.GetProperty("orders").GetArrayLength();
        Assert.True(count > 0);
        var audit = await second.CreateClient().GetFromJsonAsync<JsonElement>("/api/audit?limit=50");
        Assert.Single(audit.GetProperty("entries").EnumerateArray(), e => e.GetProperty("action").GetString() == "INGEST");
    }
}
