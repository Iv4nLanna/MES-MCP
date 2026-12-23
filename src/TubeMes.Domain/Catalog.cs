namespace TubeMes.Domain;

/// <summary>Fixed master data for the fictional plant. No real company data.</summary>
public static class Catalog
{
    public const string PlantName = "Demo Tube Mill (fictional)";

    public static IReadOnlyList<Machine> Machines { get; } =
    [
        new() { Code = "FORM-01", Name = "Roll forming mill", Type = MachineType.Forming, IdealCycleTimeSeconds = 5.0 },
        new() { Code = "WELD-01", Name = "HF induction welder", Type = MachineType.Welding, IdealCycleTimeSeconds = 5.0 },
        new() { Code = "CUT-01", Name = "Flying cut-off saw", Type = MachineType.Cutting, IdealCycleTimeSeconds = 4.5 },
    ];

    public static IReadOnlyList<DowntimeReason> Reasons { get; } =
    [
        new() { Code = "PREVENTIVE_MAINTENANCE", Description = "Scheduled preventive maintenance", Category = DowntimeCategory.Planned },
        new() { Code = "MATERIAL_SHORTAGE", Description = "Waiting for steel strip coil", Category = DowntimeCategory.Unplanned },
        new() { Code = "OPERATOR_UNAVAILABLE", Description = "No operator at the station", Category = DowntimeCategory.Unplanned },
        new() { Code = "QUALITY_HOLD", Description = "Line held by quality inspection", Category = DowntimeCategory.Unplanned },
        new() { Code = "ROLL_CHANGE", Description = "Forming roll changeover for a new tube size", Category = DowntimeCategory.Unplanned, AppliesTo = MachineType.Forming },
        new() { Code = "STRIP_JAM", Description = "Strip jammed at the forming entry", Category = DowntimeCategory.Unplanned, AppliesTo = MachineType.Forming },
        new() { Code = "ROLL_MISALIGNMENT", Description = "Forming rolls out of alignment", Category = DowntimeCategory.Unplanned, AppliesTo = MachineType.Forming },
        new() { Code = "IMPEDER_FAILURE", Description = "Weld impeder failure or overheating", Category = DowntimeCategory.Unplanned, AppliesTo = MachineType.Welding },
        new() { Code = "COOLING_WATER_LOW", Description = "Low cooling water flow at the welder", Category = DowntimeCategory.Unplanned, AppliesTo = MachineType.Welding },
        new() { Code = "WELD_POWER_FAULT", Description = "HF generator power fault", Category = DowntimeCategory.Unplanned, AppliesTo = MachineType.Welding },
        new() { Code = "SAW_BLADE_CHANGE", Description = "Saw blade worn, blade change", Category = DowntimeCategory.Unplanned, AppliesTo = MachineType.Cutting },
        new() { Code = "LENGTH_SETUP", Description = "Cut length setup for a new order", Category = DowntimeCategory.Unplanned, AppliesTo = MachineType.Cutting },
        new() { Code = "CONVEYOR_JAM", Description = "Run-out conveyor jam", Category = DowntimeCategory.Unplanned, AppliesTo = MachineType.Cutting },
    ];

    public static bool ReasonAppliesTo(DowntimeReason r, MachineType t) => r.AppliesTo is null || r.AppliesTo == t;
}
