using Microsoft.EntityFrameworkCore;
using TubeMes.Domain;

namespace TubeMes.Api.Data;

public enum ChangeStatus { Pending, Approved, Rejected, Applied, Expired }

public static class ChangeTypes
{
    public const string DowntimeReason = "SET_DOWNTIME_REASON";
    public const string OrderPriority = "SET_ORDER_PRIORITY";
    public const string LotHold = "PLACE_LOT_HOLD";
}

/// <summary>Single-row table with the plant clock written by the simulator.</summary>
public sealed class PlantInfo
{
    public int Id { get; set; } = 1;
    public required string Name { get; set; }
    public int Seed { get; set; }
    public DateTimeOffset SimulatedNow { get; set; }
    public DateTimeOffset HistoryStart { get; set; }
}

/// <summary>A proposed write. It only changes data after a human approves it and the caller applies it.</summary>
public sealed class ChangeRequest
{
    public Guid Id { get; set; }
    public required string Type { get; set; }
    public required string TargetId { get; set; }
    public required string PayloadJson { get; set; }
    public required string BeforeJson { get; set; }
    public required string AfterJson { get; set; }
    public required string PayloadHash { get; set; }
    public ChangeStatus Status { get; set; }
    public required string RequestedBy { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public string? DecidedBy { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string? DecisionComment { get; set; }
    public string? AppliedBy { get; set; }
    public DateTimeOffset? AppliedAt { get; set; }
}

/// <summary>Append-only record of every write: who, when, before and after.</summary>
public sealed class AuditEntry
{
    public long Id { get; set; }
    public DateTimeOffset At { get; set; }
    public required string Actor { get; set; }
    public string? ApprovedBy { get; set; }
    public required string Action { get; set; }
    public required string EntityType { get; set; }
    public required string EntityId { get; set; }
    public required string BeforeJson { get; set; }
    public required string AfterJson { get; set; }
    public Guid? ChangeRequestId { get; set; }
}

public sealed class MesDb(DbContextOptions<MesDb> options) : DbContext(options)
{
    public DbSet<PlantInfo> Plant => Set<PlantInfo>();
    public DbSet<Machine> Machines => Set<Machine>();
    public DbSet<DowntimeReason> Reasons => Set<DowntimeReason>();
    public DbSet<ProductionOrder> Orders => Set<ProductionOrder>();
    public DbSet<ProductionRecord> Records => Set<ProductionRecord>();
    public DbSet<DowntimeEvent> Downtimes => Set<DowntimeEvent>();
    public DbSet<MachineStatus> Statuses => Set<MachineStatus>();
    public DbSet<Coil> Coils => Set<Coil>();
    public DbSet<CoilUsage> CoilUsages => Set<CoilUsage>();
    public DbSet<QualityMeasurement> Measurements => Set<QualityMeasurement>();
    public DbSet<QualityHold> Holds => Set<QualityHold>();
    public DbSet<ChangeRequest> Changes => Set<ChangeRequest>();
    public DbSet<AuditEntry> Audit => Set<AuditEntry>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<PlantInfo>().ToTable("plant_info").HasKey(x => x.Id);
        b.Entity<PlantInfo>().Property(x => x.Id).ValueGeneratedNever();

        b.Entity<Machine>(e =>
        {
            e.ToTable("machines").HasKey(x => x.Code);
            e.Property(x => x.Type).HasConversion<string>();
        });
        b.Entity<DowntimeReason>(e =>
        {
            e.ToTable("downtime_reasons").HasKey(x => x.Code);
            e.Property(x => x.Category).HasConversion<string>();
            e.Property(x => x.AppliesTo).HasConversion<string>();
        });
        b.Entity<ProductionOrder>(e =>
        {
            e.ToTable("production_orders").HasKey(x => x.Code);
            e.Property(x => x.Status).HasConversion<string>();
            e.HasIndex(x => new { x.Status, x.Priority });
        });
        b.Entity<ProductionRecord>(e =>
        {
            e.ToTable("production_records").HasKey(x => x.Id);
            e.HasIndex(x => new { x.MachineCode, x.Start });
            e.HasOne<Machine>().WithMany().HasForeignKey(x => x.MachineCode);
            e.HasOne<ProductionOrder>().WithMany().HasForeignKey(x => x.OrderCode);
        });
        b.Entity<DowntimeEvent>(e =>
        {
            e.ToTable("downtime_events").HasKey(x => x.Id);
            e.HasIndex(x => new { x.MachineCode, x.Start });
            e.HasOne<Machine>().WithMany().HasForeignKey(x => x.MachineCode);
            e.HasOne<DowntimeReason>().WithMany().HasForeignKey(x => x.ReasonCode);
            e.Property(x => x.Note).HasMaxLength(500);
        });
        b.Entity<MachineStatus>(e =>
        {
            e.ToTable("machine_status").HasKey(x => x.MachineCode);
            e.Property(x => x.State).HasConversion<string>();
        });
        b.Entity<Coil>(e => { e.ToTable("coils").HasKey(x => x.CoilId); e.HasIndex(x => x.HeatNumber); });
        b.Entity<CoilUsage>(e =>
        {
            e.ToTable("coil_usages").HasKey(x => x.Id);
            e.HasIndex(x => x.OrderCode);
            e.HasIndex(x => x.CoilId);
            e.HasOne<Coil>().WithMany().HasForeignKey(x => x.CoilId);
            e.HasOne<ProductionOrder>().WithMany().HasForeignKey(x => x.OrderCode);
        });
        b.Entity<QualityMeasurement>(e =>
        {
            e.ToTable("quality_measurements").HasKey(x => x.Id);
            e.HasIndex(x => new { x.MachineCode, x.Characteristic, x.MeasuredAt });
            e.HasOne<Machine>().WithMany().HasForeignKey(x => x.MachineCode);
            e.HasOne<ProductionOrder>().WithMany().HasForeignKey(x => x.OrderCode);
        });
        b.Entity<QualityHold>(e =>
        {
            e.ToTable("quality_holds").HasKey(x => x.LotCode);
            e.HasOne<ProductionOrder>().WithMany().HasForeignKey(x => x.OrderCode);
            e.Property(x => x.Reason).HasMaxLength(500);
        });
        b.Entity<ChangeRequest>(e =>
        {
            e.ToTable("change_requests").HasKey(x => x.Id);
            e.Property(x => x.Status).HasConversion<string>();
            e.Property(x => x.PayloadJson).HasColumnType("text");
            e.Property(x => x.BeforeJson).HasColumnType("jsonb");
            e.Property(x => x.AfterJson).HasColumnType("jsonb");
        });
        b.Entity<AuditEntry>(e =>
        {
            e.ToTable("audit_log").HasKey(x => x.Id);
            e.Property(x => x.BeforeJson).HasColumnType("jsonb");
            e.Property(x => x.AfterJson).HasColumnType("jsonb");
            e.HasIndex(x => x.At);
        });
    }
}
