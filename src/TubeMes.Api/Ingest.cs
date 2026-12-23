using Microsoft.EntityFrameworkCore;
using TubeMes.Api.Data;
using TubeMes.Domain;

namespace TubeMes.Api;

public sealed class IngestService(MesDb db, TimeProvider time, ShopFloorState state)
{
    public async Task<object> IngestAsync(SimulationDataset ds, string actor, CancellationToken ct)
    {
        if (ds.Machines.Count == 0 || ds.SimulatedNow <= ds.HistoryStart)
            throw ApiException.BadRequest("INVALID_DATASET", "The dataset has no machines or an invalid clock.");
        if (await db.Plant.AnyAsync(ct) || await db.Machines.AnyAsync(ct))
            throw ApiException.Conflict("ALREADY_SEEDED", "The MES already has plant data. Reset the database to load a new dataset.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.Plant.Add(new PlantInfo { Name = Catalog.PlantName, Seed = ds.Seed, SimulatedNow = ds.SimulatedNow, HistoryStart = ds.HistoryStart });
        db.Machines.AddRange(ds.Machines);
        db.Reasons.AddRange(ds.Reasons);
        db.Orders.AddRange(ds.Orders);
        await db.SaveChangesAsync(ct);
        db.Records.AddRange(ds.Records);
        db.Downtimes.AddRange(ds.Downtimes);
        db.Statuses.AddRange(ds.Statuses);
        db.Coils.AddRange(ds.Coils);
        await db.SaveChangesAsync(ct);
        db.CoilUsages.AddRange(ds.CoilUsages);
        db.Measurements.AddRange(ds.Measurements);
        db.Audit.Add(new AuditEntry
        {
            At = time.GetUtcNow(), Actor = actor, Action = "INGEST", EntityType = "plant", EntityId = "1",
            BeforeJson = "{}",
            AfterJson = System.Text.Json.JsonSerializer.Serialize(new { seed = ds.Seed, simulated_now = ds.SimulatedNow, orders = ds.Orders.Count, records = ds.Records.Count, downtimes = ds.Downtimes.Count }, Json.Options),
        });
        await db.SaveChangesAsync(ct);
        await ResetSequencesAsync(db, ct);
        await tx.CommitAsync(ct);
        state.HistoryLoaded = true;
        return new { seed = ds.Seed, simulated_now = ds.SimulatedNow, orders = ds.Orders.Count, records = ds.Records.Count, downtimes = ds.Downtimes.Count };
    }

    /// <summary>Level 3/4 data for an MQTT replay: machines, reason codes and orders (what an ERP interface would send).</summary>
    public async Task<object> IngestMasterAsync(ShopFloor.MasterData m, CancellationToken ct)
    {
        if (m.Machines is not { Count: > 0 } || m.Orders is null || m.Reasons is null)
            throw ApiException.BadRequest("INVALID_DATASET", "Master data needs machines, reasons and orders.");
        if (await db.Machines.AnyAsync(ct))
            throw ApiException.Conflict("ALREADY_SEEDED", "The MES already has master data. Reset the database to load a new dataset.");
        db.Machines.AddRange(m.Machines);
        db.Reasons.AddRange(m.Reasons);
        db.Orders.AddRange(m.Orders);
        await db.SaveChangesAsync(ct);
        return new { machines = m.Machines.Count, reasons = m.Reasons.Count, orders = m.Orders.Count };
    }

    /// <summary>Explicit ids were inserted; move the identity sequences past them.</summary>
    public static async Task ResetSequencesAsync(MesDb db, CancellationToken ct)
    {
        foreach (var table in new[] { "downtime_events", "production_records", "coil_usages", "quality_measurements" })
            await db.Database.ExecuteSqlRawAsync($"SELECT setval(pg_get_serial_sequence('{table}','id'), (SELECT COALESCE(MAX(id),1) FROM {table}))", ct);
    }
}
