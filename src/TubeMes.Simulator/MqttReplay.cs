using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MQTTnet;
using MQTTnet.Protocol;
using TubeMes.Domain;

namespace TubeMes.Simulator;

/// <summary>
/// Plays the dataset into the MES the way a line would: orders and master data over REST (the ERP side),
/// every machine event over MQTT (the PLC side, ISA-95 level 2). See <see cref="ShopFloor"/> for the topics.
/// </summary>
public static class MqttReplay
{
    public sealed record Status(bool MqttEnabled, bool Subscribed, bool HistoryLoaded, long MessagesReceived, long MessagesApplied, string? Waiting, string? LastError);

    public static async Task<int> RunAsync(SimulationDataset ds, HttpClient api, string brokerHost, int brokerPort, string root,
        TextWriter log, CancellationToken ct = default, TimeSpan? loadTimeout = null)
    {
        // 1. The MES adapter must be subscribed first: a plain MQTT broker does not keep events for a subscriber it has never seen.
        Status? status = null;
        for (var attempt = 1; attempt <= 60; attempt++)
        {
            status = await TryStatusAsync(api, ct);
            if (status is { HistoryLoaded: true }) { log.WriteLine("MES already has the history, nothing to do."); return 0; }
            if (status is { MqttEnabled: false }) { log.WriteLine("The MES has no MQTT adapter configured (Mes__Mqtt__Host)."); return 2; }
            if (status is { Subscribed: true }) break;
            log.WriteLine($"Waiting for the MES shop-floor adapter (attempt {attempt}/60)...");
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
        }
        if (status is not { Subscribed: true }) { log.WriteLine("Gave up waiting for the MES adapter."); return 1; }

        // 2. Master data and orders (level 3/4).
        var master = await api.PostAsJsonAsync("/api/ingest/master", ShopFloor.Master(ds), Json.Options, ct);
        if (master.StatusCode == HttpStatusCode.Conflict) log.WriteLine("Master data already loaded; replaying shop-floor events again (they are idempotent).");
        else if (!master.IsSuccessStatusCode) { log.WriteLine($"Master data failed ({(int)master.StatusCode}): {await master.Content.ReadAsStringAsync(ct)}"); return 1; }

        // 3. Shop-floor events (level 2).
        var messages = ShopFloor.Messages(ds, root);
        using var client = new MqttClientFactory().CreateMqttClient();
        await client.ConnectAsync(new MqttClientOptionsBuilder().WithTcpServer(brokerHost, brokerPort).WithClientId("line-1-plc-gateway").Build(), ct);
        foreach (var m in messages)
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(m.Payload, m.Payload.GetType(), Json.Options);
            await client.PublishAsync(new MqttApplicationMessageBuilder()
                .WithTopic(m.Topic)
                .WithPayload(payload)
                .WithContentType("application/json")
                .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
                .WithRetainFlag(m.Retain)
                .Build(), ct);
        }
        await client.DisconnectAsync(cancellationToken: ct);
        log.WriteLine($"Published {messages.Count} shop-floor messages under {root}/");

        // 4. Wait until the MES confirms that every event is stored.
        var deadline = DateTime.UtcNow + (loadTimeout ?? TimeSpan.FromMinutes(3));
        while (DateTime.UtcNow < deadline)
        {
            status = await TryStatusAsync(api, ct);
            if (status is { HistoryLoaded: true })
            {
                log.WriteLine($"MES loaded the history: {status.MessagesApplied} messages applied.");
                return 0;
            }
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
        }
        log.WriteLine($"The MES did not confirm the load in time. Last status: {status}");
        return 1;
    }

    public static async Task<Status?> TryStatusAsync(HttpClient api, CancellationToken ct)
    {
        try
        {
            var res = await api.GetAsync("/api/ingest/status", ct);
            if (!res.IsSuccessStatusCode) return null;
            return await res.Content.ReadFromJsonAsync<Status>(Json.Options, ct);
        }
        catch (HttpRequestException) { return null; }
    }
}
