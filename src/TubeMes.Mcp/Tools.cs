using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace TubeMes.Mcp;

/// <summary>
/// MCP tools over the fictional tube-mill MES. Read tools are safe to call freely.
/// Write tools work in two steps: propose_* returns a preview and a change_id and changes nothing;
/// a human approves the change outside this server; apply_change executes it only after that approval.
/// </summary>
[McpServerToolType]
public sealed class MesTools(MesClient mes)
{
    private const string PeriodHelp =
        "ISO-8601 UTC on a whole hour, e.g. 2026-01-14T00:00:00Z (a plain date 2026-01-14 means 00:00Z). " +
        "The period is [from, to). 'Today' and 'yesterday' refer to the plant clock (get_plant_clock), not your own date.";

    private const string MachineHelp = "Machine code: FORM-01 (roll forming), WELD-01 (HF welder) or CUT-01 (cut-off saw). Omit for all machines.";

    // ------------------------------------------------------------------ reads

    [McpServerTool(Name = "get_plant_clock", ReadOnly = true, Idempotent = true, OpenWorld = false, Title = "Plant clock")]
    [Description("Returns the plant's current simulated time (UTC) and ready-made periods for today, yesterday and the last 7 days. " +
                 "Call this first whenever a question says today, yesterday, this shift or last week.")]
    public Task<CallToolResult> GetPlantClock(CancellationToken ct) => mes.GetAsync("/api/clock", ct: ct);

    [McpServerTool(Name = "get_machine_status", ReadOnly = true, Idempotent = true, OpenWorld = false, Title = "Machine status")]
    [Description("Current state of each machine at the plant clock: RUNNING or STOPPED, since when (UTC), minutes in that state, " +
                 "the current production order, the open stop with its reason (null = not classified yet) and the last hour's good and scrap counts in tubes.")]
    public Task<CallToolResult> GetMachineStatus(
        [Description(MachineHelp)] string? machine_code = null,
        CancellationToken ct = default)
        => mes.GetAsync("/api/machines", new Dictionary<string, object?> { ["machine_code"] = machine_code }, ct);

    [McpServerTool(Name = "list_production_orders", ReadOnly = true, Idempotent = true, OpenWorld = false, Title = "Production orders")]
    [Description("Lists production orders. Default 'queue' = orders not completed, in line sequence: IN_PROGRESS first, then RELEASED by priority " +
                 "(1 = highest, 5 = lowest) and due date, then PLANNED. Each order has product, outer diameter and wall thickness in mm, length in m, " +
                 "planned quantity and good tubes cut so far, priority, due date (UTC) and a late flag.")]
    public Task<CallToolResult> ListProductionOrders(
        [Description("One of: queue (default), in_progress, released, planned, completed (newest first), all.")] string? status = null,
        [Description("Maximum orders to return, 1-100. Default 20.")] int? limit = null,
        CancellationToken ct = default)
        => mes.GetAsync("/api/orders", new Dictionary<string, object?> { ["status"] = status, ["limit"] = limit }, ct);

    [McpServerTool(Name = "get_oee", ReadOnly = true, Idempotent = true, OpenWorld = false, Title = "OEE")]
    [Description("OEE for a period, per machine, with its components: availability, performance and quality (ratios 0..1), planned production, run " +
                 "and downtime minutes, and good/scrap counts in tubes. Planned stops (preventive maintenance) are excluded from planned time. " +
                 "Use granularity day, shift or hour to see when a drop happened. Max period 31 days (hour granularity: 2 days).")]
    public Task<CallToolResult> GetOee(
        [Description("Start of the period. " + PeriodHelp)] string from,
        [Description("End of the period (exclusive). " + PeriodHelp)] string to,
        [Description(MachineHelp)] string? machine_code = null,
        [Description("One of: total (default), day, shift (A 06-14, B 14-22, C 22-06 UTC), hour.")] string? granularity = null,
        CancellationToken ct = default)
        => mes.GetAsync("/api/oee", new Dictionary<string, object?>
        {
            ["machine_code"] = machine_code, ["from"] = from, ["to"] = to, ["granularity"] = granularity,
        }, ct);

    [McpServerTool(Name = "get_top_downtime_causes", ReadOnly = true, Idempotent = true, OpenWorld = false, Title = "Top downtime causes")]
    [Description("Pareto of stop reasons in a period: minutes lost (clipped to the period), number of stops and share of the total, largest first. " +
                 "Unplanned stops only unless include_planned is true. Stops nobody classified yet appear as UNCLASSIFIED.")]
    public Task<CallToolResult> GetTopDowntimeCauses(
        [Description("Start of the period. " + PeriodHelp)] string from,
        [Description("End of the period (exclusive). " + PeriodHelp)] string to,
        [Description(MachineHelp)] string? machine_code = null,
        [Description("How many causes to return, 1-20. Default 5.")] int? top = null,
        [Description("Also count planned stops (preventive maintenance). Default false.")] bool? include_planned = null,
        CancellationToken ct = default)
        => mes.GetAsync("/api/downtime/top-causes", new Dictionary<string, object?>
        {
            ["machine_code"] = machine_code, ["from"] = from, ["to"] = to, ["top"] = top, ["include_planned"] = include_planned,
        }, ct);

    [McpServerTool(Name = "list_downtime_events", ReadOnly = true, Idempotent = true, OpenWorld = false, Title = "Downtime events")]
    [Description("Individual stops in a period, newest first: event_id, machine, start/end (UTC, end null if still stopped), duration in minutes, " +
                 "reason and category. Use unclassified_only=true to find stops that still need a reason (then use propose_downtime_reason).")]
    public Task<CallToolResult> ListDowntimeEvents(
        [Description("Start of the period. " + PeriodHelp)] string from,
        [Description("End of the period (exclusive). " + PeriodHelp)] string to,
        [Description(MachineHelp)] string? machine_code = null,
        [Description("Only stops without a reason. Default false.")] bool? unclassified_only = null,
        [Description("Maximum events to return, 1-200. Default 50.")] int? limit = null,
        CancellationToken ct = default)
        => mes.GetAsync("/api/downtime/events", new Dictionary<string, object?>
        {
            ["machine_code"] = machine_code, ["from"] = from, ["to"] = to, ["unclassified_only"] = unclassified_only, ["limit"] = limit,
        }, ct);

    [McpServerTool(Name = "list_downtime_reasons", ReadOnly = true, Idempotent = true, OpenWorld = false, Title = "Downtime reasons")]
    [Description("Valid stop reason codes, with description, category (PLANNED or UNPLANNED) and the machine type each applies to.")]
    public Task<CallToolResult> ListDowntimeReasons(
        [Description(MachineHelp)] string? machine_code = null,
        CancellationToken ct = default)
        => mes.GetAsync("/api/downtime/reasons", new Dictionary<string, object?> { ["machine_code"] = machine_code }, ct);

    // ------------------------------------------------------------------ writes (two steps)

    [McpServerTool(Name = "propose_downtime_reason", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false, Title = "Propose stop reason")]
    [Description("Step 1 of 2. Proposes setting the reason (and optional note) of one stop. Changes NOTHING: it returns a preview (before/after) and a " +
                 "change_id. Show the preview to the user and ask them to approve it in the MES; only a human with the approver key can approve. " +
                 "Then call apply_change with the change_id.")]
    public Task<CallToolResult> ProposeDowntimeReason(
        McpServer server,
        [Description("The event_id from list_downtime_events or get_machine_status.")] long event_id,
        [Description("A reason code valid for that machine, from list_downtime_reasons, e.g. COOLING_WATER_LOW.")] string reason_code,
        [Description("Optional free text, max 500 characters, e.g. what the operator reported.")] string? note = null,
        CancellationToken ct = default)
        => mes.PostAsync("/api/changes/downtime-reason", new { event_id, reason_code, note }, Actor(server), ct);

    [McpServerTool(Name = "propose_order_priority", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false, Title = "Propose order priority")]
    [Description("Step 1 of 2. Proposes a new priority for a RELEASED or PLANNED order (1 = highest, 5 = lowest), which moves it in the line queue. " +
                 "Changes NOTHING: returns a preview with the queue position before and after, and a change_id. A human must approve it, then call apply_change.")]
    public Task<CallToolResult> ProposeOrderPriority(
        McpServer server,
        [Description("Order code, e.g. PO-0039, from list_production_orders.")] string order_code,
        [Description("New priority, integer 1 (highest) to 5 (lowest).")] int new_priority,
        [Description("Optional reason for the change, max 500 characters.")] string? comment = null,
        CancellationToken ct = default)
        => mes.PostAsync("/api/changes/order-priority", new { order_code, new_priority, comment }, Actor(server), ct);

    [McpServerTool(Name = "get_change_status", ReadOnly = true, Idempotent = true, OpenWorld = false, Title = "Change status")]
    [Description("Status of a proposed change: PENDING (waiting for a human), APPROVED, REJECTED, APPLIED or EXPIRED, with who decided and when.")]
    public Task<CallToolResult> GetChangeStatus(
        [Description("The change_id (UUID) returned by a propose_* tool.")] string change_id,
        CancellationToken ct = default)
        => Guid.TryParse(change_id, out var id)
            ? mes.GetAsync($"/api/changes/{id}", ct: ct)
            : Task.FromResult(InvalidChangeId(change_id));

    [McpServerTool(Name = "apply_change", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false, Title = "Apply approved change")]
    [Description("Step 2 of 2. Executes a change ONLY if a human already approved it; otherwise it fails with APPROVAL_REQUIRED and nothing changes. " +
                 "The server checks the approval, the expiry, and that the data still matches the approved preview. Every applied change is written to the audit log.")]
    public Task<CallToolResult> ApplyChange(
        McpServer server,
        [Description("The change_id (UUID) returned by a propose_* tool.")] string change_id,
        CancellationToken ct = default)
        => Guid.TryParse(change_id, out var id)
            ? mes.PostAsync($"/api/changes/{id}/apply", null, Actor(server), ct)
            : Task.FromResult(InvalidChangeId(change_id));

    private static string Actor(McpServer server)
    {
        var client = server.ClientInfo?.Name;
        return string.IsNullOrWhiteSpace(client) ? "ai-agent via mcp" : $"ai-agent via mcp ({client})";
    }

    private static CallToolResult InvalidChangeId(string value) => MesClient.Result(
        System.Text.Json.JsonSerializer.Serialize(new
        {
            error_code = "INVALID_CHANGE_ID",
            message = $"'{value}' is not a UUID.",
            field = "change_id",
            hint = "Use the change_id exactly as returned by propose_downtime_reason or propose_order_priority.",
        }, TubeMes.Domain.Json.Options), isError: true);
}
