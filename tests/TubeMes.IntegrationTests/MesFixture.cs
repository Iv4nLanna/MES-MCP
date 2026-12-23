using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Testcontainers.PostgreSql;
using TubeMes.Domain;
using TubeMes.Simulator;

namespace TubeMes.IntegrationTests;

/// <summary>Real PostgreSQL in a container + the real MES API in memory, loaded with the default simulator dataset.</summary>
public sealed class MesFixture : IAsyncLifetime
{
    public const string McpKey = "test-mcp-key";
    public const string ApproverKey = "test-approver-key";
    public const string IngestKey = "test-ingest-key";

    private readonly PostgreSqlContainer _pg = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public WebApplicationFactory<TubeMes.Api.KeyGuard> Api { get; private set; } = null!;
    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));
    public SimulationDataset Dataset { get; } = Generator.Generate();

    public async Task InitializeAsync()
    {
        await _pg.StartAsync();
        Api = new WebApplicationFactory<TubeMes.Api.KeyGuard>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:Mes", _pg.GetConnectionString());
            b.UseSetting("Mes:Keys:Mcp", McpKey);
            b.UseSetting("Mes:Keys:Approver", ApproverKey);
            b.UseSetting("Mes:Keys:Ingest", IngestKey);
            b.ConfigureServices(s => s.AddSingleton<TimeProvider>(Time));
        });

        using var http = Client(IngestKey);
        var res = await http.PostAsync("/api/ingest", JsonContent.Create(Dataset, options: Json.Options));
        res.EnsureSuccessStatusCode();
    }

    public HttpClient Client(string? key = null, string? actor = null)
    {
        var c = Api.CreateClient();
        if (key is not null) c.DefaultRequestHeaders.Add("X-Api-Key", key);
        if (actor is not null) c.DefaultRequestHeaders.Add("X-Actor", actor);
        return c;
    }

    public static async Task<JsonElement> ReadJson(HttpResponseMessage res)
        => JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement.Clone();

    public async Task DisposeAsync()
    {
        await Api.DisposeAsync();
        await _pg.DisposeAsync();
    }
}

[CollectionDefinition("mes")]
public sealed class MesCollection : ICollectionFixture<MesFixture>;
