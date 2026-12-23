using Microsoft.EntityFrameworkCore;
using TubeMes.Api.Data;
using TubeMes.Domain;

namespace TubeMes.Api;

public sealed class IngestService(MesDb db, TimeProvider time)
{
    public async Task<object> IngestAsync(SimulationDataset ds, string actor, CancellationToken ct)
    {
        if (ds.Machines.Count == 0 || ds.SimulatedNow <= ds.HistoryStart)
            throw ApiException.BadRequest("INVALID_DATASET", "The dataset has no machines or an invalid clock.");
        if (await db.Plant.AnyAsync(ct))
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
        // Explicit ids were inserted; move the identity sequences past them.
        await db.Database.ExecuteSqlRawAsync("SELECT setval(pg_get_serial_sequence('downtime_events','id'), (SELECT COALESCE(MAX(id),1) FROM downtime_events))", ct);
        await db.Database.ExecuteSqlRawAsync("SELECT setval(pg_get_serial_sequence('production_records','id'), (SELECT COALESCE(MAX(id),1) FROM production_records))", ct);
        await db.Database.ExecuteSqlRawAsync("SELECT setval(pg_get_serial_sequence('coil_usages','id'), (SELECT COALESCE(MAX(id),1) FROM coil_usages))", ct);
        await db.Database.ExecuteSqlRawAsync("SELECT setval(pg_get_serial_sequence('quality_measurements','id'), (SELECT COALESCE(MAX(id),1) FROM quality_measurements))", ct);
        await tx.CommitAsync(ct);
        return new { seed = ds.Seed, simulated_now = ds.SimulatedNow, orders = ds.Orders.Count, records = ds.Records.Count, downtimes = ds.Downtimes.Count };
    }
}
