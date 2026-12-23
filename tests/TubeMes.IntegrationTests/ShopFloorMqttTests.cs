using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using MQTTnet;
using MQTTnet.Protocol;
using Testcontainers.PostgreSql;
using TubeMes.Domain;
using TubeMes.Simulator;

namespace TubeMes.IntegrationTests;

/// <summary>
/// ISA-95 level 2 path: a real Mosquitto broker and a second database. The simulator publishes like a PLC gateway,
/// the MES adapter stores the events. A twin MES loaded with the same dataset through POST /api/ingest is the reference.
/// </summary>
public sealed class MqttFixture : IAsyncLifetime
{
    private const string Conf = "listener 1883\nallow_anonymous true\npersistence false\nlog_dest stdout\nlog_type notice\n";
    private readonly PostgreSqlContainer _pg = new PostgreSqlBuilder("postgres:17-alpine").Build();
    private readonly PostgreSqlContainer _pgRest = new PostgreSqlBuilder("postgres:17-alpine").Build();
    public IContainer Broker { get; } = new ContainerBuilder("eclipse-mosquitto:2.0.23")
        .WithResourceMapping(Encoding.UTF8.GetBytes(Conf), "/mosquitto/config/mosquitto.conf")
        .WithPortBinding(1883, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(1883))
        .Build();

    public WebApplicationFactory<TubeMes.Api.KeyGuard> Api { get; private set; } = null!;
    public WebApplicationFactory<TubeMes.Api.KeyGuard> RestTwin { get; private set; } = null!;
    public SimulationDataset Dataset { get; } = Generator.Generate();
    public int ReplayExitCode { get; private set; }
    public string ReplayLog { get; private set; } = "";
    public int BrokerPort => Broker.GetMappedPublicPort(1883);

    public async Task InitializeAsync()
    {
        await Task.WhenAll(_pg.StartAsync(), _pgRest.StartAsync(), Broker.StartAsync());
        Api = Factory(_pg, mqtt: true);
        RestTwin = Factory(_pgRest, mqtt: false);
        using (var twin = RestTwin.CreateClient())
        {
            twin.DefaultRequestHeaders.Add("X-Api-Key", MesFixture.IngestKey);
            (await twin.PostAsync("/api/ingest", JsonContent.Create(Dataset, options: Json.Options))).EnsureSuccessStatusCode();
        }
        using var http = Ingest();
        var log = new StringWriter();
        ReplayExitCode = await MqttReplay.RunAsync(Dataset, http, Broker.Hostname, BrokerPort, ShopFloor.DefaultRoot, log, loadTimeout: TimeSpan.FromMinutes(2));
        ReplayLog = log.ToString();
    }

    private WebApplicationFactory<TubeMes.Api.KeyGuard> Factory(PostgreSqlContainer pg, bool mqtt) =>
        new WebApplicationFactory<TubeMes.Api.KeyGuard>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:Mes", pg.GetConnectionString());
            b.UseSetting("Mes:Keys:Mcp", MesFixture.McpKey);
            b.UseSetting("Mes:Keys:Approver", MesFixture.ApproverKey);
            b.UseSetting("Mes:Keys:Ingest", MesFixture.IngestKey);
            if (mqtt)
            {
                b.UseSetting("Mes:Mqtt:Host", Broker.Hostname);
                b.UseSetting("Mes:Mqtt:Port", BrokerPort.ToString());
            }
            b.ConfigureServices(s => s.AddSingleton<TimeProvider>(new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero))));
        });

    public HttpClient Ingest()
    {
        var c = Api.CreateClient();
        c.DefaultRequestHeaders.Add("X-Api-Key", MesFixture.IngestKey);
        return c;
    }

    public async Task DisposeAsync()
    {
        await Api.DisposeAsync();
        await RestTwin.DisposeAsync();
        await _pg.DisposeAsync();
        await _pgRest.DisposeAsync();
        await Broker.DisposeAsync();
    }
}

public sealed class ShopFloorMqttTests(MqttFixture mqtt) : IClassFixture<MqttFixture>
{
    [Fact]
    public void Replay_over_mqtt_completes()
    {
        Assert.True(mqtt.ReplayExitCode == 0, mqtt.ReplayLog);
        Assert.Contains("MES loaded the history", mqtt.ReplayLog);
    }

    [Theory]
    [InlineData("/api/clock")]
    [InlineData("/api/machines")]
    [InlineData("/api/orders?limit=100")]
    [InlineData("/api/oee?from=2026-01-01T00:00:00Z&to=2026-01-15T10:00:00Z&granularity=day")]
    [InlineData("/api/downtime/events?from=2026-01-01T00:00:00Z&to=2026-01-15T10:00:00Z&limit=200")]
    [InlineData("/api/downtime/top-causes?from=2026-01-01T00:00:00Z&to=2026-01-15T10:00:00Z&top=20")]
    [InlineData("/api/spc?from=2026-01-14T10:00:00Z&to=2026-01-15T10:00:00Z")]
    [InlineData("/api/trace?order_code=PO-0035")]
    [InlineData("/api/shift-report?date=2026-01-14&shift=B")]
    public async Task Mqtt_loaded_mes_answers_exactly_like_the_rest_loaded_one(string url)
    {
        Assert.Equal(0, mqtt.ReplayExitCode);
        var fromRest = await mqtt.RestTwin.CreateClient().GetStringAsync(url);
        var fromMqtt = await mqtt.Api.CreateClient().GetStringAsync(url);
        Assert.Equal(fromRest, fromMqtt);
    }

    [Fact]
    public async Task Duplicate_and_malformed_messages_change_nothing()
    {
        Assert.Equal(0, mqtt.ReplayExitCode);
        using var http = mqtt.Ingest();
        var before = await Status(http);
        var oeeBefore = await mqtt.Api.CreateClient().GetStringAsync("/api/oee?from=2026-01-01T00:00:00Z&to=2026-01-15T10:00:00Z");

        // QoS 1 means "at least once": send every event a second time, plus one broken counter message.
        var messages = ShopFloor.Messages(mqtt.Dataset);
        using var client = new MqttClientFactory().CreateMqttClient();
        await client.ConnectAsync(new MqttClientOptionsBuilder().WithTcpServer(mqtt.Broker.Hostname, mqtt.BrokerPort).WithClientId("test-duplicates").Build());
        await client.PublishAsync(new MqttApplicationMessageBuilder().WithTopic($"{ShopFloor.DefaultRoot}/CUT-01/counts")
            .WithPayload("{\"id\": \"not a number\"}").WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce).Build());
        foreach (var m in messages)
            await client.PublishAsync(new MqttApplicationMessageBuilder().WithTopic(m.Topic)
                .WithPayload(JsonSerializer.SerializeToUtf8Bytes(m.Payload, m.Payload.GetType(), Json.Options))
                .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce).Build());
        await client.DisconnectAsync();

        var target = before.GetProperty("messages_applied").GetInt64() + messages.Count + 1;
        JsonElement after = before;
        for (var i = 0; i < 120 && after.GetProperty("messages_applied").GetInt64() < target; i++)
        {
            await Task.Delay(250);
            after = await Status(http);
        }
        Assert.Equal(target, after.GetProperty("messages_applied").GetInt64());
        Assert.Contains("Malformed counts message", after.GetProperty("last_error").GetString());
        Assert.Equal(oeeBefore, await mqtt.Api.CreateClient().GetStringAsync("/api/oee?from=2026-01-01T00:00:00Z&to=2026-01-15T10:00:00Z"));
        const string stops = "/api/downtime/top-causes?from=2026-01-01T00:00:00Z&to=2026-01-15T10:00:00Z&top=20";
        Assert.Equal(await mqtt.RestTwin.CreateClient().GetStringAsync(stops), await mqtt.Api.CreateClient().GetStringAsync(stops));
    }

    private static async Task<JsonElement> Status(HttpClient http) => await http.GetFromJsonAsync<JsonElement>("/api/ingest/status");
}
