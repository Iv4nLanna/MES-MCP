namespace TubeMes.Domain;

/// <summary>Machine families on the fictional tube mill line.</summary>
public enum MachineType { Forming, Welding, Cutting }

public enum MachineState { Running, Stopped }

/// <summary>Lifecycle of a production order. Only Released orders can be re-prioritised.</summary>
public enum OrderStatus { Planned, Released, InProgress, Completed }

/// <summary>Planned stops are excluded from planned production time (OEE availability). Unplanned stops count as losses.</summary>
public enum DowntimeCategory { Planned, Unplanned }

public sealed class Machine
{
    public required string Code { get; set; }
    public required string Name { get; set; }
    public MachineType Type { get; set; }
    /// <summary>Ideal cycle time, in seconds per tube.</summary>
    public double IdealCycleTimeSeconds { get; set; }
}

public sealed class DowntimeReason
{
    public required string Code { get; set; }
    public required string Description { get; set; }
    public DowntimeCategory Category { get; set; }
    /// <summary>Machine type this reason applies to, or null when it applies to every machine.</summary>
    public MachineType? AppliesTo { get; set; }
}

public sealed class ProductionOrder
{
    public required string Code { get; set; }
    public required string Product { get; set; }
    public double OuterDiameterMm { get; set; }
    public double WallThicknessMm { get; set; }
    public double LengthM { get; set; }
    /// <summary>Planned quantity, in tubes.</summary>
    public int QuantityPlanned { get; set; }
    /// <summary>1 = highest priority, 5 = lowest.</summary>
    public int Priority { get; set; }
    public OrderStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset DueAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}

/// <summary>Production count ("apontamento") for one machine and one order inside one clock hour.</summary>
public sealed class ProductionRecord
{
    public long Id { get; set; }
    public required string MachineCode { get; set; }
    public required string OrderCode { get; set; }
    public DateTimeOffset Start { get; set; }
    public DateTimeOffset End { get; set; }
    public int GoodQty { get; set; }
    public int ScrapQty { get; set; }
}

public sealed class DowntimeEvent
{
    public long Id { get; set; }
    public required string MachineCode { get; set; }
    public DateTimeOffset Start { get; set; }
    /// <summary>Null while the stop is still ongoing.</summary>
    public DateTimeOffset? End { get; set; }
    /// <summary>Null when the operator has not classified the stop yet.</summary>
    public string? ReasonCode { get; set; }
    public string? Note { get; set; }
}

/// <summary>Current state of a machine at the plant clock's "now".</summary>
public sealed class MachineStatus
{
    public required string MachineCode { get; set; }
    public MachineState State { get; set; }
    public DateTimeOffset Since { get; set; }
    public string? CurrentOrderCode { get; set; }
    public long? OpenDowntimeEventId { get; set; }
}
