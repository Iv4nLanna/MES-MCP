namespace TubeMes.Domain;

/// <summary>Everything the simulator produces, sent to the MES in one ingest call.</summary>
public sealed class SimulationDataset
{
    public int Seed { get; set; }
    /// <summary>The plant's "now". All data ends here and the MES answers relative to it.</summary>
    public DateTimeOffset SimulatedNow { get; set; }
    public DateTimeOffset HistoryStart { get; set; }
    public List<Machine> Machines { get; set; } = [];
    public List<DowntimeReason> Reasons { get; set; } = [];
    public List<ProductionOrder> Orders { get; set; } = [];
    public List<ProductionRecord> Records { get; set; } = [];
    public List<DowntimeEvent> Downtimes { get; set; } = [];
    public List<MachineStatus> Statuses { get; set; } = [];
    public List<Coil> Coils { get; set; } = [];
    public List<CoilUsage> CoilUsages { get; set; } = [];
    public List<QualityMeasurement> Measurements { get; set; } = [];
}
