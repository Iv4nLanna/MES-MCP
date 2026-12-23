namespace TubeMes.Domain;

/// <summary>
/// The level 2 -> level 3 contract: how the shop floor (PLCs, HMIs, gauges) talks to the MES over MQTT.
///
/// Topics follow the ISA-95 equipment hierarchy, Unified Namespace style:
///   {root}/{machine}/state          machine state now (retained)
///   {root}/{machine}/counts         hourly good/scrap counter snapshot for one order
///   {root}/{machine}/stops          one stop: start, end (null while ongoing), reason from the HMI (null if not entered)
///   {root}/{machine}/coil           a coil loaded on the forming mill and the metres it fed into an order
///   {root}/{machine}/quality/{char} one in-line gauge reading
///   {root}/replay                   end of a history replay, with the expected counts
/// with {root} = tubemill/plant-1/line-1. Payloads are JSON (snake_case), one event per message, each with its own id,
/// so a message delivered twice (MQTT QoS 1) is applied once.
///
/// Master data (machines, reason codes) and production orders are level 3/4 data. They do not come from the shop
/// floor, so they are loaded through the REST API, as an ERP interface would.
/// </summary>
public static class ShopFloor
{
    public const string DefaultRoot = "tubemill/plant-1/line-1";

    public const string State = "state", Counts = "counts", Stops = "stops", CoilKind = "coil", Quality = "quality", Replay = "replay";

    public sealed record CoilLoaded(Coil Coil, CoilUsage Usage);

    public sealed record ReplayEnd(int Seed, DateTimeOffset SimulatedNow, DateTimeOffset HistoryStart,
        int Records, int Downtimes, int Statuses, int Coils, int CoilUsages, int Measurements);

    public sealed record MasterData(List<Machine> Machines, List<DowntimeReason> Reasons, List<ProductionOrder> Orders);

    public sealed record Message(string Topic, object Payload, bool Retain, DateTimeOffset At);

    public static MasterData Master(SimulationDataset ds) => new(ds.Machines, ds.Reasons, ds.Orders);

    public static ReplayEnd End(SimulationDataset ds) => new(ds.Seed, ds.SimulatedNow, ds.HistoryStart,
        ds.Records.Count, ds.Downtimes.Count, ds.Statuses.Count, ds.Coils.Count, ds.CoilUsages.Count, ds.Measurements.Count);

    /// <summary>The whole history as shop-floor messages, in the order a PLC would have sent them, then the end marker.</summary>
    public static IReadOnlyList<Message> Messages(SimulationDataset ds, string root = DefaultRoot)
    {
        var coils = ds.Coils.ToDictionary(c => c.CoilId);
        var forming = ds.Machines.First(m => m.Type == MachineType.Forming).Code;
        var events = new List<Message>();
        events.AddRange(ds.Records.Select(r => new Message($"{root}/{r.MachineCode}/{Counts}", r, false, r.End)));
        events.AddRange(ds.Downtimes.Select(d => new Message($"{root}/{d.MachineCode}/{Stops}", d, false, d.End ?? d.Start)));
        events.AddRange(ds.CoilUsages.Select(u => new Message($"{root}/{forming}/{CoilKind}", new CoilLoaded(coils[u.CoilId], u), false, u.Start)));
        events.AddRange(ds.Measurements.Select(m => new Message($"{root}/{m.MachineCode}/{Quality}/{m.Characteristic}", m, false, m.MeasuredAt)));
        var ordered = events.OrderBy(e => e.At).ThenBy(e => e.Topic, StringComparer.Ordinal).ToList();
        ordered.AddRange(ds.Statuses.Select(s => new Message($"{root}/{s.MachineCode}/{State}", s, true, ds.SimulatedNow)));
        ordered.Add(new Message($"{root}/{Replay}", End(ds), false, ds.SimulatedNow));
        return ordered;
    }

    /// <summary>Splits a topic under <paramref name="root"/> into machine and kind. Returns false for topics it does not know.</summary>
    public static bool TryParse(string topic, string root, out string? machine, out string kind)
    {
        machine = null; kind = "";
        if (!topic.StartsWith(root + "/", StringComparison.Ordinal)) return false;
        var parts = topic[(root.Length + 1)..].Split('/');
        if (parts is [Replay]) { kind = Replay; return true; }
        if (parts.Length == 2 && parts[1] is State or Counts or Stops or CoilKind) { machine = parts[0]; kind = parts[1]; return true; }
        if (parts.Length == 3 && parts[1] == Quality) { machine = parts[0]; kind = Quality; return true; }
        return false;
    }
}
