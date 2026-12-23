using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TubeMes.Api.Data;
using TubeMes.Domain;

namespace TubeMes.Api;

public sealed class ChangeOptions
{
    /// <summary>How long a proposal stays valid, for both approval and apply. Minutes.</summary>
    public int TtlMinutes { get; set; } = 30;
    /// <summary>Where a human approves changes (the dashboard). Shown to the AI in every preview.</summary>
    public string PublicUrl { get; set; } = "http://localhost:8080";
}

public sealed record DowntimeReasonProposal(long? EventId, string? ReasonCode, string? Note);
public sealed record OrderPriorityProposal(string? OrderCode, int? NewPriority, string? Comment);
public sealed record LotHoldProposal(string? LotCode, string? Reason);
public sealed record Decision(string? Comment);

/// <summary>
/// Two-step writes. Step 1 (propose) stores a change request and returns a preview; nothing in the MES changes.
/// A human approves it with a separate key. Step 2 (apply) executes it only if it is approved, not expired,
/// untampered and the data still looks like the preview. Every applied change writes an audit entry in the same transaction.
/// </summary>
public sealed class ChangeService(MesDb db, PlantClock clock, Industry industry, TimeProvider time, IOptions<ChangeOptions> options)
{
    private readonly ChangeOptions _opt = options.Value;
    private static readonly JsonSerializerOptions J = Json.Options;

    // ---------------- step 1: propose ----------------

    public async Task<object> ProposeDowntimeReasonAsync(DowntimeReasonProposal p, string actor, CancellationToken ct)
    {
        await clock.GetAsync(ct);
        if (p.EventId is null)
            throw ApiException.BadRequest("MISSING_PARAMETER", "'event_id' is required.", "event_id", hint: "Find the id with the downtime events list (unclassified_only=true).");
        if (string.IsNullOrWhiteSpace(p.ReasonCode))
            throw ApiException.BadRequest("MISSING_PARAMETER", "'reason_code' is required.", "reason_code", hint: "Get valid codes from the downtime reasons list for the machine.");
        if (p.Note is { Length: > 500 })
            throw ApiException.BadRequest("NOTE_TOO_LONG", "'note' can have at most 500 characters.", "note");

        var ev = await db.Downtimes.AsNoTracking().SingleOrDefaultAsync(e => e.Id == p.EventId, ct)
            ?? throw ApiException.NotFound("UNKNOWN_DOWNTIME_EVENT", $"Downtime event {p.EventId} does not exist.", "event_id",
                hint: "List downtime events for the machine and period to get a valid event_id.");
        var machine = await db.Machines.AsNoTracking().SingleAsync(m => m.Code == ev.MachineCode, ct);
        var allowed = (await db.Reasons.AsNoTracking().ToListAsync(ct)).Where(r => Catalog.ReasonAppliesTo(r, machine.Type)).Select(r => r.Code).OrderBy(c => c).ToList();
        var code = p.ReasonCode.Trim().ToUpperInvariant();
        if (!allowed.Contains(code))
            throw ApiException.BadRequest("REASON_NOT_ALLOWED", $"Reason '{p.ReasonCode}' does not exist or does not apply to {machine.Code} ({machine.Type}).", "reason_code", allowed);
        var note = string.IsNullOrWhiteSpace(p.Note) ? null : p.Note.Trim();
        if (ev.ReasonCode == code && ev.Note == note)
            throw ApiException.BadRequest("NO_CHANGE", $"Event {ev.Id} already has reason {code} and the same note.", "reason_code");

        var payload = new { event_id = ev.Id, reason_code = code, note };
        var before = DowntimeSnapshot(ev);
        var after = DowntimeSnapshot(new DowntimeEvent { Id = ev.Id, MachineCode = ev.MachineCode, Start = ev.Start, End = ev.End, ReasonCode = code, Note = note });
        return await CreateAsync(ChangeTypes.DowntimeReason, ev.Id.ToString(), payload, before, after, actor, ct);
    }

    public async Task<object> ProposeOrderPriorityAsync(OrderPriorityProposal p, string actor, CancellationToken ct)
    {
        await clock.GetAsync(ct);
        if (string.IsNullOrWhiteSpace(p.OrderCode))
            throw ApiException.BadRequest("MISSING_PARAMETER", "'order_code' is required.", "order_code");
        if (p.NewPriority is null or < 1 or > 5)
            throw ApiException.BadRequest("INVALID_PRIORITY", "'new_priority' must be an integer from 1 (highest) to 5 (lowest).", "new_priority",
                ["1", "2", "3", "4", "5"]);
        if (p.Comment is { Length: > 500 })
            throw ApiException.BadRequest("COMMENT_TOO_LONG", "'comment' can have at most 500 characters.", "comment");

        var orders = await db.Orders.AsNoTracking().ToListAsync(ct);
        var order = orders.SingleOrDefault(o => string.Equals(o.Code, p.OrderCode.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw ApiException.NotFound("UNKNOWN_ORDER", $"Order '{p.OrderCode}' does not exist.", "order_code",
                hint: "List production orders (status=queue) to get valid order codes.");
        if (order.Status is not (OrderStatus.Released or OrderStatus.Planned))
            throw ApiException.Conflict("ORDER_NOT_REPRIORITIZABLE", $"Order {order.Code} is {order.Status}; only RELEASED or PLANNED orders can be re-prioritised.");
        if (order.Priority == p.NewPriority)
            throw ApiException.BadRequest("NO_CHANGE", $"Order {order.Code} already has priority {order.Priority}.", "new_priority");

        var before = OrderSnapshot(order, orders);
        var changed = orders.Select(o => o.Code == order.Code ? CopyWithPriority(o, p.NewPriority.Value) : o).ToList();
        var after = OrderSnapshot(changed.Single(o => o.Code == order.Code), changed);
        var payload = new { order_code = order.Code, new_priority = p.NewPriority.Value, comment = string.IsNullOrWhiteSpace(p.Comment) ? null : p.Comment.Trim() };
        return await CreateAsync(ChangeTypes.OrderPriority, order.Code, payload, before, after, actor, ct);
    }

    public async Task<object> ProposeLotHoldAsync(LotHoldProposal p, string actor, CancellationToken ct)
    {
        await clock.GetAsync(ct);
        if (string.IsNullOrWhiteSpace(p.LotCode))
            throw ApiException.BadRequest("MISSING_PARAMETER", "'lot_code' is required.", "lot_code", hint: "Lot code = ORDER-yyyyMMdd-SHIFT, e.g. PO-0035-20260114-C. trace_material lists the lots of an order.");
        if (string.IsNullOrWhiteSpace(p.Reason))
            throw ApiException.BadRequest("MISSING_PARAMETER", "'reason' is required: say what was found and why the lot should be inspected.", "reason");
        if (p.Reason.Length > 500)
            throw ApiException.BadRequest("REASON_TOO_LONG", "'reason' can have at most 500 characters.", "reason");
        // Validates the code and that tubes of this lot exist (INVALID_LOT_CODE / UNKNOWN_LOT otherwise).
        var lot = System.Text.Json.JsonSerializer.SerializeToElement(await industry.TraceAsync(null, null, p.LotCode, ct), J);
        var code = lot.GetProperty("lot_code").GetString()!;
        var order = lot.GetProperty("order_code").GetString()!;
        if (await db.Holds.AsNoTracking().AnyAsync(h => h.LotCode == code, ct))
            throw ApiException.Conflict("ALREADY_ON_HOLD", $"Lot {code} is already on hold.");

        var reason = p.Reason.Trim();
        var payload = new { lot_code = code, order_code = order, reason };
        return await CreateAsync(ChangeTypes.LotHold, code, payload, HoldSnapshot(code, null), HoldSnapshot(code, reason), actor, ct);
    }

    private async Task<object> CreateAsync(string type, string target, object payload, JsonNode before, JsonNode after, string actor, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var payloadJson = JsonSerializer.Serialize(payload, J);
        var cr = new ChangeRequest
        {
            Id = Guid.NewGuid(),
            Type = type,
            TargetId = target,
            PayloadJson = payloadJson,
            BeforeJson = before.ToJsonString(),
            AfterJson = after.ToJsonString(),
            PayloadHash = Hash(type, target, payloadJson),
            Status = ChangeStatus.Pending,
            RequestedBy = actor,
            RequestedAt = now,
            ExpiresAt = now.AddMinutes(_opt.TtlMinutes),
        };
        db.Changes.Add(cr);
        await db.SaveChangesAsync(ct);
        return Describe(cr);
    }

    // ---------------- human decision ----------------

    public async Task<object> DecideAsync(Guid id, bool approve, Decision d, string approver, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var cr = await LockAsync(id, ct);
        ExpireIfNeeded(cr);
        if (cr.Status == ChangeStatus.Expired)
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            throw new ApiException(410, new ApiError("CHANGE_EXPIRED", $"Change {id} expired at {cr.ExpiresAt:O}.", Hint: "Ask the AI to propose it again."));
        }
        if (cr.Status != ChangeStatus.Pending)
            throw ApiException.Conflict("CHANGE_NOT_PENDING", $"Change {id} is {cr.Status.ToString().ToUpperInvariant()}, only PENDING changes can be decided.");

        var beforeStatus = cr.Status;
        cr.Status = approve ? ChangeStatus.Approved : ChangeStatus.Rejected;
        cr.DecidedBy = approver;
        cr.DecidedAt = time.GetUtcNow();
        cr.DecisionComment = d.Comment is { Length: > 500 } c ? c[..500] : d.Comment;
        db.Audit.Add(new AuditEntry
        {
            At = cr.DecidedAt.Value,
            Actor = approver,
            Action = approve ? "APPROVE_CHANGE" : "REJECT_CHANGE",
            EntityType = "change_request",
            EntityId = cr.Id.ToString(),
            BeforeJson = JsonSerializer.Serialize(new { status = beforeStatus }, J),
            AfterJson = JsonSerializer.Serialize(new { status = cr.Status, comment = cr.DecisionComment }, J),
            ChangeRequestId = cr.Id,
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Describe(cr);
    }

    // ---------------- step 2: apply ----------------

    public async Task<object> ApplyAsync(Guid id, string actor, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var cr = await LockAsync(id, ct);
        ExpireIfNeeded(cr);
        switch (cr.Status)
        {
            case ChangeStatus.Pending:
                throw ApiException.Conflict("APPROVAL_REQUIRED",
                    $"Change {id} has not been approved by a human yet, so nothing was changed.",
                    $"Ask the user to approve it at {_opt.PublicUrl}/#approvals, then call apply again with the same change_id. Do not create a new proposal.");
            case ChangeStatus.Rejected:
                throw ApiException.Conflict("CHANGE_REJECTED", $"Change {id} was rejected by {cr.DecidedBy}: {cr.DecisionComment ?? "no comment"}. Nothing was changed.");
            case ChangeStatus.Applied:
                throw ApiException.Conflict("ALREADY_APPLIED", $"Change {id} was already applied at {cr.AppliedAt:O}.");
            case ChangeStatus.Expired:
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                throw new ApiException(410, new ApiError("CHANGE_EXPIRED", $"Change {id} expired at {cr.ExpiresAt:O}. Nothing was changed.", Hint: "Propose the change again."));
        }

        if (Hash(cr.Type, cr.TargetId, cr.PayloadJson) != cr.PayloadHash)
            throw ApiException.Conflict("PAYLOAD_TAMPERED", $"Change {id} payload does not match its hash. Nothing was changed.");

        var expectedBefore = JsonNode.Parse(cr.BeforeJson)!;
        JsonNode current, after;
        string entityType;
        using var payload = JsonDocument.Parse(cr.PayloadJson);
        var p = payload.RootElement;

        if (cr.Type == ChangeTypes.DowntimeReason)
        {
            entityType = "downtime_event";
            var ev = await db.Downtimes.SingleAsync(e => e.Id == p.GetProperty("event_id").GetInt64(), ct);
            current = DowntimeSnapshot(ev);
            EnsureNotStale(cr, expectedBefore, current);
            ev.ReasonCode = p.GetProperty("reason_code").GetString();
            ev.Note = p.GetProperty("note").ValueKind == JsonValueKind.Null ? null : p.GetProperty("note").GetString();
            after = DowntimeSnapshot(ev);
        }
        else if (cr.Type == ChangeTypes.OrderPriority)
        {
            entityType = "production_order";
            var orders = await db.Orders.ToListAsync(ct);
            var order = orders.Single(o => o.Code == p.GetProperty("order_code").GetString());
            current = OrderSnapshot(order, orders);
            EnsureNotStale(cr, expectedBefore, current);
            order.Priority = p.GetProperty("new_priority").GetInt32();
            after = OrderSnapshot(order, orders);
        }
        else if (cr.Type == ChangeTypes.LotHold)
        {
            entityType = "tube_lot";
            var code = p.GetProperty("lot_code").GetString()!;
            var existing = await db.Holds.SingleOrDefaultAsync(h => h.LotCode == code, ct);
            current = HoldSnapshot(code, existing?.Reason);
            EnsureNotStale(cr, expectedBefore, current);
            var reason = p.GetProperty("reason").GetString()!;
            db.Holds.Add(new QualityHold
            {
                LotCode = code, OrderCode = p.GetProperty("order_code").GetString()!, Reason = reason,
                HeldAt = time.GetUtcNow(), HeldBy = cr.RequestedBy, ApprovedBy = cr.DecidedBy,
            });
            after = HoldSnapshot(code, reason);
        }
        else throw new InvalidOperationException($"Unknown change type {cr.Type}");

        var now = time.GetUtcNow();
        cr.Status = ChangeStatus.Applied;
        cr.AppliedAt = now;
        cr.AppliedBy = actor;
        var audit = new AuditEntry
        {
            At = now,
            Actor = actor,
            ApprovedBy = cr.DecidedBy,
            Action = cr.Type,
            EntityType = entityType,
            EntityId = cr.TargetId,
            BeforeJson = current.ToJsonString(),
            AfterJson = after.ToJsonString(),
            ChangeRequestId = cr.Id,
        };
        db.Audit.Add(audit);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return new
        {
            applied = true,
            change = Describe(cr),
            audit_entry_id = audit.Id,
            before = current,
            after,
        };
    }

    // ---------------- reads ----------------

    public async Task<object> GetAsync(Guid id, CancellationToken ct)
    {
        var cr = await db.Changes.SingleOrDefaultAsync(c => c.Id == id, ct)
            ?? throw ApiException.NotFound("UNKNOWN_CHANGE", $"Change {id} does not exist.", "change_id");
        if (ExpireIfNeeded(cr)) await db.SaveChangesAsync(ct);
        return Describe(cr);
    }

    public async Task<object> ListAsync(string? status, int? limit, CancellationToken ct)
    {
        var all = await db.Changes.OrderByDescending(c => c.RequestedAt).Take(Math.Clamp(limit ?? 50, 1, 200)).ToListAsync(ct);
        if (all.Count(ExpireIfNeeded) > 0) await db.SaveChangesAsync(ct);
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<ChangeStatus>(status, true, out var s))
                throw ApiException.BadRequest("INVALID_STATUS", $"Unknown status '{status}'.", "status", Enum.GetNames<ChangeStatus>().Select(n => n.ToUpperInvariant()).ToList());
            all = all.Where(c => c.Status == s).ToList();
        }
        return new { changes = all.Select(Describe) };
    }

    public async Task<object> AuditAsync(int? limit, CancellationToken ct)
    {
        var rows = await db.Audit.AsNoTracking().OrderByDescending(a => a.Id).Take(Math.Clamp(limit ?? 50, 1, 200)).ToListAsync(ct);
        return new
        {
            entries = rows.Select(a => new
            {
                a.Id, a.At, a.Actor, approved_by = a.ApprovedBy, a.Action, entity_type = a.EntityType, entity_id = a.EntityId,
                before = JsonNode.Parse(a.BeforeJson), after = JsonNode.Parse(a.AfterJson), change_request_id = a.ChangeRequestId,
            }),
        };
    }

    // ---------------- helpers ----------------

    private async Task<ChangeRequest> LockAsync(Guid id, CancellationToken ct)
        => await db.Changes.FromSql($"SELECT * FROM change_requests WHERE id = {id} FOR UPDATE").SingleOrDefaultAsync(ct)
           ?? throw ApiException.NotFound("UNKNOWN_CHANGE", $"Change {id} does not exist.", "change_id", hint: "Use the change_id returned by the propose call.");

    private bool ExpireIfNeeded(ChangeRequest cr)
    {
        if (cr.Status is ChangeStatus.Pending or ChangeStatus.Approved && time.GetUtcNow() > cr.ExpiresAt)
        {
            cr.Status = ChangeStatus.Expired;
            return true;
        }
        return false;
    }

    private static void EnsureNotStale(ChangeRequest cr, JsonNode expected, JsonNode current)
    {
        if (!JsonNode.DeepEquals(expected, current))
            throw ApiException.Conflict("STALE_PREVIEW",
                $"The data changed after change {cr.Id} was proposed, so the approved preview is no longer true. Nothing was changed.",
                "Propose the change again so a human can approve the current data.");
    }

    public static string Hash(string type, string target, string payloadJson)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{type}\n{target}\n{payloadJson}")));

    private static JsonNode DowntimeSnapshot(DowntimeEvent e) => JsonSerializer.SerializeToNode(new
    {
        event_id = e.Id, machine_code = e.MachineCode, start = e.Start, end = e.End, reason_code = e.ReasonCode, note = e.Note,
    }, J)!;

    private static JsonNode OrderSnapshot(ProductionOrder o, List<ProductionOrder> all)
    {
        var position = Queries.QueueOrder(all.Where(x => x.Status != OrderStatus.Completed)).ToList().FindIndex(x => x.Code == o.Code) + 1;
        return JsonSerializer.SerializeToNode(new { order_code = o.Code, status = o.Status, priority = o.Priority, queue_position = position }, J)!;
    }

    private static JsonNode HoldSnapshot(string lotCode, string? reason)
        => JsonSerializer.SerializeToNode(new { lot_code = lotCode, on_hold = reason is not null, hold_reason = reason }, J)!;

    private static ProductionOrder CopyWithPriority(ProductionOrder o, int priority) => new()
    {
        Code = o.Code, Product = o.Product, OuterDiameterMm = o.OuterDiameterMm, WallThicknessMm = o.WallThicknessMm, LengthM = o.LengthM,
        QuantityPlanned = o.QuantityPlanned, Priority = priority, Status = o.Status, CreatedAt = o.CreatedAt, DueAt = o.DueAt,
        StartedAt = o.StartedAt, CompletedAt = o.CompletedAt,
    };

    private object Describe(ChangeRequest c) => new
    {
        change_id = c.Id,
        type = c.Type,
        target_id = c.TargetId,
        status = c.Status,
        before = JsonNode.Parse(c.BeforeJson),
        after = JsonNode.Parse(c.AfterJson),
        payload = JsonNode.Parse(c.PayloadJson),
        payload_hash = c.PayloadHash,
        requested_by = c.RequestedBy,
        requested_at = c.RequestedAt,
        expires_at = c.ExpiresAt,
        decided_by = c.DecidedBy,
        decided_at = c.DecidedAt,
        decision_comment = c.DecisionComment,
        applied_by = c.AppliedBy,
        applied_at = c.AppliedAt,
        next_step = c.Status switch
        {
            ChangeStatus.Pending => $"Nothing has changed yet. A human must approve this change at {_opt.PublicUrl}/#approvals. After approval, call apply with this change_id.",
            ChangeStatus.Approved => "Approved by a human. Call apply with this change_id to execute it.",
            ChangeStatus.Rejected => "Rejected by a human. Do not apply it.",
            ChangeStatus.Applied => "Done. The change is in the audit log.",
            _ => "Expired. Propose it again if it is still needed.",
        },
    };
}
