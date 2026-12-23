using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MQTTnet;
using MQTTnet.Protocol;
using TubeMes.Api.Data;
using TubeMes.Domain;

namespace TubeMes.Api;

public sealed class MqttOptions
{
    /// <summary>Broker host. Empty = the MQTT adapter is off (data only through POST /api/ingest).</summary>
    public string? Host { get; set; }
    public int Port { get; set; } = 1883;
    public string TopicRoot { get; set; } = ShopFloor.DefaultRoot;
    public string ClientId { get; set; } = "tube-mes-api";
}

/// <summary>What the shop-floor adapter has done so far. Shown at GET /api/ingest/status.</summary>
public sealed class ShopFloorState
{
    private long _received, _applied;
    public bool Enabled { get; set; }
    public bool Connected { get; set; }
    public bool Subscribed { get; set; }
    public bool HistoryLoaded { get; set; }
    public long Received => Interlocked.Read(ref _received);
    public long Applied => Interlocked.Read(ref _applied);
    public string? Waiting { get; set; }
    public string? LastError { get; set; }
    public ShopFloor.ReplayEnd? PendingEnd { get; set; }
    public void CountReceived() => Interlocked.Increment(ref _received);
    public void CountApplied(int n) => Interlocked.Add(ref _applied, n);
}

/// <summary>Writes shop-floor events to the MES tables. Idempotent: every event carries its own id.</summary>
public sealed class ShopFloorWriter(MesDb db, TimeProvider time, ShopFloorState state)
{
    public static readonly ActivitySource Source = new("TubeMes.ShopFloor");

    public async Task ApplyAsync(IReadOnlyList<(string Kind, string Json)> batch, CancellationToken ct)
    {
        using var activity = Source.StartActivity("shop-floor apply", ActivityKind.Consumer);
        activity?.SetTag("messaging.system", "mqtt");
        activity?.SetTag("messaging.batch.message_count", batch.Count);

        T Parse<T>(string json) => JsonSerializer.Deserialize<T>(json, Json.Options) ?? throw new JsonException("empty payload");
        var records = new Dictionary<long, ProductionRecord>();
        var stops = new Dictionary<long, DowntimeEvent>();
        var statuses = new Dictionary<string, MachineStatus>();
        var coils = new Dictionary<string, Coil>();
        var usages = new Dictionary<long, CoilUsage>();
        var measurements = new Dictionary<long, QualityMeasurement>();
        foreach (var (kind, json) in batch)
        {
            try
            {
            switch (kind)
            {
                case ShopFloor.Counts: { var r = Parse<ProductionRecord>(json); records[r.Id] = r; break; }
                case ShopFloor.Stops: { var d = Parse<DowntimeEvent>(json); stops[d.Id] = d; break; }
                case ShopFloor.State: { var s = Parse<MachineStatus>(json); statuses[s.MachineCode] = s; break; }
                case ShopFloor.CoilKind: { var c = Parse<ShopFloor.CoilLoaded>(json); coils[c.Coil.CoilId] = c.Coil; usages[c.Usage.Id] = c.Usage; break; }
                case ShopFloor.Quality: { var m = Parse<QualityMeasurement>(json); measurements[m.Id] = m; break; }
                case ShopFloor.Replay: state.PendingEnd = Parse<ShopFloor.ReplayEnd>(json); break;
            }
            }
            catch (JsonException ex)
            {
                // A malformed event cannot become valid by retrying: report it and keep the rest of the batch.
                state.LastError = $"Malformed {kind} message dropped: {ex.Message}";
                activity?.AddEvent(new ActivityEvent("malformed message dropped"));
            }
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Insert-if-missing for immutable events; upsert for the ones that change (stops get an end and a reason, state changes).
        var haveRecords = await db.Records.Where(r => records.Keys.Contains(r.Id)).Select(r => r.Id).ToListAsync(ct);
        db.Records.AddRange(records.Values.Where(r => !haveRecords.Contains(r.Id)));
        var haveCoils = await db.Coils.Where(c => coils.Keys.Contains(c.CoilId)).Select(c => c.CoilId).ToListAsync(ct);
        db.Coils.AddRange(coils.Values.Where(c => !haveCoils.Contains(c.CoilId)));
        var haveUsages = await db.CoilUsages.Where(u => usages.Keys.Contains(u.Id)).Select(u => u.Id).ToListAsync(ct);
        db.CoilUsages.AddRange(usages.Values.Where(u => !haveUsages.Contains(u.Id)));
        var haveMeas = await db.Measurements.Where(m => measurements.Keys.Contains(m.Id)).Select(m => m.Id).ToListAsync(ct);
        db.Measurements.AddRange(measurements.Values.Where(m => !haveMeas.Contains(m.Id)));

        var existingStops = await db.Downtimes.Where(d => stops.Keys.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        foreach (var s in stops.Values)
        {
            if (existingStops.TryGetValue(s.Id, out var e))
            {
                e.End = s.End;
                // A reason already set in the MES (e.g. through an approved change) is not wiped by a later PLC message without one.
                e.ReasonCode = s.ReasonCode ?? e.ReasonCode;
                e.Note = s.Note ?? e.Note;
            }
            else db.Downtimes.Add(s);
        }
        var existingStatus = await db.Statuses.Where(s => statuses.Keys.Contains(s.MachineCode)).ToDictionaryAsync(s => s.MachineCode, ct);
        foreach (var s in statuses.Values)
        {
            if (existingStatus.TryGetValue(s.MachineCode, out var e))
            {
                e.State = s.State; e.Since = s.Since; e.CurrentOrderCode = s.CurrentOrderCode; e.OpenDowntimeEventId = s.OpenDowntimeEventId;
            }
            else db.Statuses.Add(s);
        }
        await db.SaveChangesAsync(ct);

        if (state.PendingEnd is { } end && !state.HistoryLoaded)
            await TryCompleteAsync(end, ct);
        await tx.CommitAsync(ct);
        state.CountApplied(batch.Count);
        activity?.SetTag("tubemes.history_loaded", state.HistoryLoaded);
    }

    /// <summary>The replay is complete when every expected event is in the database. Only then does the plant get its clock.</summary>
    private async Task TryCompleteAsync(ShopFloor.ReplayEnd end, CancellationToken ct)
    {
        var have = new
        {
            records = await db.Records.CountAsync(ct),
            downtimes = await db.Downtimes.CountAsync(ct),
            statuses = await db.Statuses.CountAsync(ct),
            coils = await db.Coils.CountAsync(ct),
            usages = await db.CoilUsages.CountAsync(ct),
            measurements = await db.Measurements.CountAsync(ct),
        };
        if (have.records < end.Records || have.downtimes < end.Downtimes || have.statuses < end.Statuses ||
            have.coils < end.Coils || have.usages < end.CoilUsages || have.measurements < end.Measurements)
        {
            state.Waiting = $"replay end received; waiting for events: records {have.records}/{end.Records}, stops {have.downtimes}/{end.Downtimes}, " +
                            $"coils {have.coils}/{end.Coils}, coil usages {have.usages}/{end.CoilUsages}, gauge readings {have.measurements}/{end.Measurements}, states {have.statuses}/{end.Statuses}";
            return;
        }
        if (!await db.Plant.AnyAsync(ct))
        {
            db.Plant.Add(new PlantInfo { Name = Catalog.PlantName, Seed = end.Seed, SimulatedNow = end.SimulatedNow, HistoryStart = end.HistoryStart });
            db.Audit.Add(new AuditEntry
            {
                At = time.GetUtcNow(), Actor = "shop floor via mqtt", Action = "INGEST", EntityType = "plant", EntityId = "1",
                BeforeJson = "{}",
                AfterJson = JsonSerializer.Serialize(new { seed = end.Seed, simulated_now = end.SimulatedNow, records = have.records, downtimes = have.downtimes, coils = have.coils, gauge_readings = have.measurements }, Json.Options),
            });
            await db.SaveChangesAsync(ct);
            await IngestService.ResetSequencesAsync(db, ct);
        }
        state.HistoryLoaded = true;
        state.Waiting = null;
    }
}

/// <summary>
/// The MES side of ISA-95 level 2: subscribes to the shop-floor topics and hands events to <see cref="ShopFloorWriter"/>
/// in small batches. Keeps a persistent MQTT session so events sent while it is reconnecting are not lost.
/// </summary>
public sealed class MqttIngestService(IServiceScopeFactory scopes, ShopFloorState state, IOptions<MqttOptions> options, ILogger<MqttIngestService> log)
    : BackgroundService
{
    private readonly Channel<(string Topic, string Json)> _queue = Channel.CreateUnbounded<(string, string)>(new() { SingleReader = true });

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var o = options.Value;
        state.Enabled = true;
        using (var scope = scopes.CreateScope())
            state.HistoryLoaded = await scope.ServiceProvider.GetRequiredService<MesDb>().Plant.AnyAsync(stop);

        using var client = new MqttClientFactory().CreateMqttClient();
        client.ApplicationMessageReceivedAsync += e =>
        {
            state.CountReceived();
            _queue.Writer.TryWrite((e.ApplicationMessage.Topic, e.ApplicationMessage.ConvertPayloadToString()));
            return Task.CompletedTask;
        };
        client.DisconnectedAsync += _ => { state.Connected = false; state.Subscribed = false; return Task.CompletedTask; };

        var consumer = ConsumeAsync(o.TopicRoot, stop);
        var clientOptions = new MqttClientOptionsBuilder()
            .WithTcpServer(o.Host, o.Port)
            .WithClientId(o.ClientId)
            .WithCleanStart(false)
            .WithSessionExpiryInterval(24 * 3600)
            .Build();
        while (!stop.IsCancellationRequested)
        {
            if (!client.IsConnected)
            {
                try
                {
                    await client.ConnectAsync(clientOptions, stop);
                    state.Connected = true;
                    await client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
                        .WithTopicFilter(f => f.WithTopic(o.TopicRoot + "/#").WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce))
                        .Build(), stop);
                    state.Subscribed = true;
                    log.LogInformation("Shop-floor adapter subscribed to {Topic} on {Host}:{Port}", o.TopicRoot + "/#", o.Host, o.Port);
                }
                catch (Exception ex) when (!stop.IsCancellationRequested)
                {
                    log.LogWarning("MQTT broker not reachable yet: {Message}", ex.Message);
                }
            }
            try { await Task.Delay(TimeSpan.FromSeconds(2), stop); } catch (OperationCanceledException) { break; }
        }
        _queue.Writer.TryComplete();
        await consumer;
    }

    private async Task ConsumeAsync(string root, CancellationToken stop)
    {
        var batch = new List<(string Kind, string Json)>();
        try
        {
            while (await _queue.Reader.WaitToReadAsync(stop))
            {
                batch.Clear();
                while (batch.Count < 500 && _queue.Reader.TryRead(out var m))
                {
                    if (ShopFloor.TryParse(m.Topic, root, out _, out var kind)) batch.Add((kind, m.Json));
                    else log.LogWarning("Ignored message on unknown topic {Topic}", m.Topic);
                }
                if (batch.Count == 0) continue;
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        using var scope = scopes.CreateScope();
                        await scope.ServiceProvider.GetRequiredService<ShopFloorWriter>().ApplyAsync(batch, stop);
                        break;
                    }
                    catch (Exception ex) when (attempt < 10 && !stop.IsCancellationRequested)
                    {
                        state.LastError = ex.Message;
                        log.LogWarning(ex, "Writing shop-floor events failed (attempt {Attempt}), retrying", attempt);
                        await Task.Delay(TimeSpan.FromSeconds(attempt), stop);
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
    }
}
