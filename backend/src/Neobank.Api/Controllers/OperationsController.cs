using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace Neobank.Api.Controllers;

[ApiController, Route("api/ops")]
public class OperationsController(NeobankDbContext db, LedgerService ledger) : ControllerBase
{
    public record ProposeRequest(long CaseId, long AccountId, long AmountCents, [Required] string Reason);
    public record ExternalRecordDto([Required] string RecordType, [Required] string ExternalRef, long AmountCents, DateOnly RecordDate);
    public record ImportRequest([Required] string SourceFile, [Required, MinLength(1)] List<ExternalRecordDto> Records);

    [HttpGet("cases"), Authorize(Roles = Roles.Ops)]
    public async Task<IActionResult> Cases(CancellationToken ct, string status = "OPEN") =>
        Ok(await db.Cases.Where(c => c.Status == status).OrderBy(c => c.Id).Take(200).ToListAsync(ct));

    [HttpGet("card-authorizations/{accountId:long}"), Authorize(Roles = Roles.Merchant)]
    public async Task<IActionResult> CardAuthorizations(long accountId, CancellationToken ct)
    {
        if (!await db.Accounts.AsNoTracking().AnyAsync(a => a.Id == accountId, ct))
            return NotFound();

        return Ok(await (from authorization in db.CardAuthorizations
                         join card in db.Cards on authorization.CardId equals card.Id
                         where card.AccountId == accountId
                         orderby authorization.Id descending
                         select new
                         {
                             authorization.Id,
                             authorization.AuthRef,
                             authorization.Merchant,
                             authorization.AmountCents,
                             authorization.SettledCents,
                             authorization.Status,
                             authorization.CreatedAt
                         }).Take(100).ToListAsync(ct));
    }

    public record DummyCardActionRequest([Required] string AuthRef, [Required] string Action,
        string? SettlementRef, string? ReversalRef, long AmountCents, string? Target);

    [HttpPost("dummy-card-events"), Authorize(Roles = Roles.Merchant)]
    public async Task<IActionResult> SendDummyCardAction(DummyCardActionRequest r, CancellationToken ct)
    {
        if (r.AmountCents <= 0)
            return BadRequest("Amount must be positive.");
        if (r.Action is not ("SETTLEMENT" or "REVERSAL"))
            return BadRequest("Action must be SETTLEMENT or REVERSAL.");

        var authorization = await db.CardAuthorizations.AsNoTracking()
            .SingleOrDefaultAsync(a => a.AuthRef == r.AuthRef, ct);
        if (authorization is null) return NotFound("Authorization not found.");
        if (r.Action == "SETTLEMENT")
        {
            // if (authorization.Status != "APPROVED")
            //     return BadRequest("Settlement requires an authorization on Hold.");
            // if (string.IsNullOrWhiteSpace(r.SettlementRef))
            //     return BadRequest("Settlement reference is required.");
            // if (r.AmountCents > authorization.AmountCents)
            //     return BadRequest("Settlement cannot exceed the authorization.");
            // if (await db.CardAuthorizations.AsNoTracking().AnyAsync(a => a.SettlementRef == r.SettlementRef, ct))
            //     return BadRequest("Settlement reference has already been used.");

            var payload = JsonSerializer.Serialize(new
            {
                auth_ref = r.AuthRef,
                settlement_ref = r.SettlementRef,
                amount_cents = r.AmountCents
            });
            var outcome = await ledger.ProcessEventAsync("processor",
                $"demo-settle-{Guid.NewGuid():N}", "card.settled", payload, ct);
            return Ok(new { outcome });
        }

        if (string.IsNullOrWhiteSpace(r.ReversalRef))
            return BadRequest("Reversal reference is required.");
        if (await db.JournalEntries.AsNoTracking()
            .AnyAsync(j => j.EntryType == "CARD_REVERSAL" && j.ExternalRef == r.ReversalRef, ct))
            return BadRequest("Reversal reference has already been used.");

        if (r.Target == "HOLD")
        {
            if (authorization.Status != "APPROVED")
                return BadRequest("Hold reversal requires an authorization on Hold.");
            if (r.AmountCents > authorization.AmountCents)
                return BadRequest("Hold reversal cannot exceed the authorization.");
            await db.CardAuthorizations.Where(a => a.Id == authorization.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, "RELEASED"), ct);
            return Ok(new { outcome = "POSTED", target = "HOLD" });
        }

        if (r.Target == "SETTLED")
        {
            if (authorization.Status is not ("SETTLED" or "REVERSED"))
                return BadRequest("Settlement reversal requires a settled authorization.");
            if (authorization.SettledCents is null || r.AmountCents > authorization.SettledCents)
                return BadRequest("Reversal cannot exceed the settled amount.");

            var payload = JsonSerializer.Serialize(new
            {
                auth_ref = r.AuthRef,
                reversal_ref = r.ReversalRef,
                amount_cents = r.AmountCents
            });
            var outcome = await ledger.ProcessEventAsync("processor",
                $"demo-reverse-{Guid.NewGuid():N}", "card.settlement_reversed", payload, ct);
            return Ok(new { outcome, target = "SETTLED" });
        }

        return BadRequest("Reversal target must be HOLD or SETTLED.");
    }

    public record DummyCaseRequest([Required] string Scenario, long AccountId, long AmountCents,
        [Required] string Description);

    [HttpPost("dummy-cases"), Authorize(Roles = Roles.Reviewer)]
    public async Task<IActionResult> CreateDummyCase(DummyCaseRequest r, CancellationToken ct)
    {
        if (r.AmountCents == 0) return BadRequest("Amount cannot be zero");
        if (!await db.Accounts.AnyAsync(a => a.Id == r.AccountId, ct))
            return NotFound("Account not found");

        var suffix = Guid.NewGuid().ToString("N");
        string type;
        string subject;
        object details;

        if (r.Scenario is "ORPHAN_CARD_PAYMENT" or "ORPHAN_PAYMENT" && r.AmountCents < 0)
            return BadRequest("Orphan records require a positive amount");

        switch (r.Scenario)
        {
            case "CARD_PAYMENT_CASE":
                type = "CARD_PAYMENT_CORRECTION";
                subject = $"DEMO-CARD-{suffix}";
                details = new { account_id = r.AccountId, amount_cents = r.AmountCents, source = "dummy_card_payment_case" };
                break;
            case "PAYMENT_CASE":
                type = "PAYMENT_CORRECTION";
                subject = $"DEMO-PAY-{suffix}";
                details = new { account_id = r.AccountId, amount_cents = r.AmountCents, source = "dummy_payment_case" };
                break;
            case "ORPHAN_CARD_PAYMENT":
                var card = await db.Cards.SingleOrDefaultAsync(c => c.AccountId == r.AccountId, ct);
                if (card is null) return NotFound("Card not found for account");
                var authRef = $"DEMO-AUTH-{suffix}";
                var settlementRef = $"DEMO-SETTLE-{suffix}";
                db.CardAuthorizations.Add(new CardAuthorization
                {
                    CardId = card.Id,
                    AuthRef = authRef,
                    Merchant = "Dummy orphan card merchant",
                    AmountCents = r.AmountCents,
                    Status = "SETTLED",
                    SettledCents = r.AmountCents,
                    SettlementRef = settlementRef,
                    ExpiresAt = DateTimeOffset.UtcNow.AddDays(7)
                });
                await db.SaveChangesAsync(ct);
                type = "ORPHAN_CARD_PAYMENT";
                subject = settlementRef;
                details = new
                {
                    account_id = r.AccountId,
                    auth_ref = authRef,
                    settlement_ref = settlementRef,
                    amount_cents = r.AmountCents,
                    source = "dummy_orphan_card_payment"
                };
                break;
            case "ORPHAN_PAYMENT":
                var payment = new Payment
                {
                    AccountId = r.AccountId,
                    IdempotencyKey = $"DEMO-PAYMENT-{suffix}",
                    PayeeName = "Dummy orphan payee",
                    PayeeAccount = $"DEMO-{suffix}",
                    AmountCents = r.AmountCents,
                    Status = "COMPLETED"
                };
                db.Payments.Add(payment);
                await db.SaveChangesAsync(ct);
                type = "ORPHAN_PAYMENT";
                subject = $"PAY-{payment.Id}";
                details = new
                {
                    account_id = r.AccountId,
                    payment_id = payment.Id,
                    amount_cents = r.AmountCents,
                    source = "dummy_orphan_payment"
                };
                break;
            default:
                return BadRequest("Unknown dummy case scenario");
        }

        db.Cases.Add(new OpsCase
        {
            CaseType = type,
            SubjectRef = subject,
            Details = JsonSerializer.Serialize(new
            {
                description = r.Description,
                account_id = r.AccountId,
                amount_cents = r.AmountCents,
                source = "dummy",
                record = details
            }),
            Status = "OPEN"
        });
        await db.SaveChangesAsync(ct);
        return Ok(new { type, subject });
    }

    /// <summary>Raw event, processing result and resulting ledger entries together.</summary>
    [HttpGet("events/{provider}/{eventId}"), Authorize(Roles = Roles.Ops)]
    public async Task<IActionResult> Investigate(string provider, string eventId, CancellationToken ct)
    {
        var ev = await db.InboundEvents.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Provider == provider && x.EventId == eventId, ct);
        // if (ev is null && provider == "bank-job")
        //     ev = await db.InboundEvents.AsNoTracking()
        //         .SingleOrDefaultAsync(x => (x.Provider == "worker" || x.Provider == "background-job" || x.Provider == "bank-job")
        //             && x.EventId == eventId, ct);
        if (ev is null) return NotFound();

        using var doc = JsonDocument.Parse(ev.Payload);
        string? Read(string name) => doc.RootElement.TryGetProperty(name, out var v) ? v.ToString() : null;

        var refs = new[] { Read("settlement_ref"), Read("reversal_ref"), Read("bank_ref") }
            .Where(x => x is not null).Select(x => x!).ToList();
        if (Read("payment_id") is { } paymentId) refs.AddRange([$"PAY-{paymentId}", $"RET-{paymentId}"]);

        var entries = await db.JournalEntries.Where(j => refs.Contains(j.ExternalRef!)).ToListAsync(ct);
        var entryIds = entries.Select(x => x.Id).ToList();
        var lines = await db.JournalLines.Where(l => entryIds.Contains(l.EntryId)).ToListAsync(ct);
        return Ok(new { Event = ev, Entries = entries, Lines = lines });
    }

    [HttpPost("corrections"), Authorize(Roles = Roles.Reviewer)]
    public async Task<IActionResult> Propose(ProposeRequest r, CancellationToken ct)
    {
        if (r.AmountCents == 0) return BadRequest("Amount cannot be zero");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var opsCase = await db.Cases.SingleOrDefaultAsync(c => c.Id == r.CaseId && c.Status != "RESOLVED", ct);
        if (opsCase is null) return NotFound("Open case not found");

        opsCase.Status = "INVESTIGATING";
        var correction = new Correction
        {
            CaseId = r.CaseId, AccountId = r.AccountId, AmountCents = r.AmountCents,
            Reason = r.Reason, ProposedBy = User.UserId()
        };
        db.Corrections.Add(correction);
        await db.SaveChangesAsync(ct);
        Audit("PROPOSE_CORRECTION", correction.Id.ToString());
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(correction);
    }

    [HttpPost("corrections/{id:long}/approve"), Authorize(Roles = Roles.Approver)]
    public async Task<IActionResult> Approve(long id, CancellationToken ct) =>
        Ok(new { entryId = await ledger.ApproveCorrectionAsync(id, User.UserId(), ct) }); // audited in the service

    [HttpPost("corrections/{id:long}/reject"), Authorize(Roles = Roles.Approver)]
    public async Task<IActionResult> Reject(long id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var changed = await db.Corrections.Where(c => c.Id == id && c.Status == "PROPOSED")
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, "REJECTED"), ct);
        if (changed == 0) return Conflict("Correction is not awaiting approval");
        Audit("REJECT_CORRECTION", id.ToString());
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return NoContent();
    }

    [HttpPost("reconciliations"), Authorize(Roles = Roles.Reviewer)]
    public async Task<IActionResult> Reconcile(ImportRequest r, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await db.ExternalRecords.AnyAsync(x => x.SourceFile == r.SourceFile, ct))
            return Conflict("This file has already been imported");

        db.ExternalRecords.AddRange(r.Records.Select(x => new ExternalRecord
        {
            SourceFile = r.SourceFile, RecordType = x.RecordType, ExternalRef = x.ExternalRef,
            AmountCents = x.AmountCents, RecordDate = x.RecordDate
        }));
        Audit("RECONCILE", r.SourceFile);
        await db.SaveChangesAsync(ct);
        var differences = await ledger.ReconcileAsync(r.SourceFile, ct);
        await tx.CommitAsync(ct);
        return Ok(new { r.SourceFile, differences });
    }

    private void Audit(string action, string subject) =>
        db.AuditLogs.Add(new AuditLog { Actor = User.UserId().ToString(), Action = action, SubjectRef = subject });
}
