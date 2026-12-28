using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Neobank.Data;

namespace Neobank.Worker;

public abstract class PeriodicJob(IServiceScopeFactory scopes, ILogger logger, TimeSpan interval) : BackgroundService
{
    protected ILogger Logger => logger;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(interval);
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                await RunAsync(scope.ServiceProvider.GetRequiredService<NeobankDbContext>(), ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogError(ex, "{Job} failed; retrying on the next run", GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }

    protected abstract Task RunAsync(NeobankDbContext db, CancellationToken ct);
}

/// <summary>Submits payments from the outbox. Always asks the bank for status before submitting.</summary>
public class OutboxDispatcher(IServiceScopeFactory scopes, ILogger<OutboxDispatcher> logger, IBankClient bank)
    : PeriodicJob(scopes, logger, TimeSpan.FromSeconds(10))
{
    protected override async Task RunAsync(NeobankDbContext db, CancellationToken ct)
    {
        var ids = await db.Outbox.Where(o => o.PublishedAt == null && o.Topic == "payment.submit")
            .OrderBy(o => o.Id).Select(o => o.Id).Take(50).ToListAsync(ct);

        foreach (var id in ids)
        {
            try
            {
                db.ChangeTracker.Clear();
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                var message = (await db.Outbox.FromSql(
                    $"SELECT * FROM neobank.outbox WHERE id = {id} AND published_at IS NULL FOR UPDATE SKIP LOCKED")
                    .ToListAsync(ct)).SingleOrDefault();
                if (message is null) continue; // another instance has it

                using var doc = JsonDocument.Parse(message.Payload);
                var paymentId = doc.RootElement.GetProperty("payment_id").GetInt64();
                var p = await db.Payments.AsNoTracking().SingleAsync(x => x.Id == paymentId, ct);

                if (p.Status == "PENDING" && await bank.GetStatusAsync($"PAY-{p.Id}", ct) is null)
                    await bank.SubmitAsync($"PAY-{p.Id}", p.PayeeName, p.PayeeAccount, p.AmountCents, ct);

                message.PublishedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Includes timeouts: the payment stays Pending and the message is retried.
                Logger.LogError(ex, "Outbox message {Id} not published", id);
            }
        }
    }
}

public class PaymentStatusPoller(IServiceScopeFactory scopes, ILogger<PaymentStatusPoller> logger, IBankClient bank)
    : PeriodicJob(scopes, logger, TimeSpan.FromSeconds(10))
{
    private long _lastId;

    protected override async Task RunAsync(NeobankDbContext db, CancellationToken ct)
    {
        var ids = await db.Payments.Where(p => p.Status == "PENDING" && p.Id > _lastId)
            .OrderBy(p => p.Id).Select(p => p.Id).Take(100).ToListAsync(ct);
        _lastId = ids.Count == 100 ? ids[^1] : 0; // page through all pending payments

        foreach (var id in ids)
        {
            try
            {
                var status = await bank.GetStatusAsync($"PAY-{id}", ct);
                if (status is not ("COMPLETED" or "RETURNED" or "REJECTED")) continue;

                var type = "payment." + status.ToLowerInvariant();
                var outcome = await new LedgerService(db).ProcessEventAsync("bank-poll", $"{id}:{status}", type,
                    JsonSerializer.Serialize(new { payment_id = id }), ct);
                Logger.LogInformation("Payment {Id}: {Status} -> {Outcome}", id, status, outcome);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                Logger.LogError(ex, "Status check failed for payment {Id}", id);
            }
        }
    }
}

public class HoldExpiryJob(IServiceScopeFactory scopes, ILogger<HoldExpiryJob> logger)
    : PeriodicJob(scopes, logger, TimeSpan.FromSeconds(10))
{
    protected override async Task RunAsync(NeobankDbContext db, CancellationToken ct)
    {
        var count = await new LedgerService(db).ExpireHoldsAsync(ct);
        if (count > 0) Logger.LogInformation("Expired {Count} card holds", count);
    }
}

public class CardSettlementJob(IServiceScopeFactory scopes, ILogger<CardSettlementJob> logger)
    : PeriodicJob(scopes, logger, TimeSpan.FromSeconds(10))
{
    private readonly TimeSpan _delay = TimeSpan.FromSeconds(30);

    protected override async Task RunAsync(NeobankDbContext db, CancellationToken ct)
    {
        var cutoff = DateTimeOffset.UtcNow - _delay;
        var ids = await db.CardAuthorizations
            .Where(a => a.Status == "APPROVED" && a.CreatedAt <= cutoff)
            .OrderBy(a => a.Id)
            .Select(a => a.Id)
            .Take(100)
            .ToListAsync(ct);

        foreach (var id in ids)
        {
            var outcome = await new LedgerService(db).SettleApprovedCardAsync(id, ct);
            if (outcome is "POSTED" or "ALREADY_SETTLED")
            {
                var authorization = await db.CardAuthorizations.AsNoTracking()
                    .SingleAsync(a => a.Id == id, ct);
                if (authorization.Status != "SETTLED")
                    throw new InvalidOperationException(
                        $"Card authorization {id} did not transition from Hold to Settled (outcome: {outcome}).");
                var payload = JsonSerializer.Serialize(new
                {
                    auth_ref = authorization.AuthRef,
                    settlement_ref = authorization.SettlementRef ?? $"WORKER-SETTLE-{id}",
                    amount_cents = authorization.SettledCents ?? authorization.AmountCents
                });
                var eventId = $"card-settle-{id}";
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO neobank.inbound_event
                        (provider, event_id, event_type, payload, outcome)
                    VALUES ('bank-job', {eventId}, 'card.settled', {payload}::jsonb, {outcome})
                    ON CONFLICT (provider, event_id) DO UPDATE
                    SET outcome = EXCLUDED.outcome,
                        payload = EXCLUDED.payload,
                        last_received_at = now()
                    """, ct);
                Logger.LogInformation("Card authorization {Id} transitioned from Hold to Settled: {Outcome}", id, outcome);
            }
        }
    }
}

public class IncomingTransferClearJob(IServiceScopeFactory scopes, ILogger<IncomingTransferClearJob> logger)
    : PeriodicJob(scopes, logger, TimeSpan.FromSeconds(10))
{
    protected override async Task RunAsync(NeobankDbContext db, CancellationToken ct)
    {
        var cutoff = DateTimeOffset.UtcNow.AddSeconds(-30);
        var transfers = await db.IncomingTransfers
            .Where(t => t.CreatedAt <= cutoff
                && (t.Status == "PENDING" || t.Status == "CLEARED"))
            .OrderBy(t => t.Id)
            .Select(t => new { t.Id, t.BankRef, t.Status })
            .Take(100)
            .ToListAsync(ct);

        var cleared = 0;
        foreach (var transfer in transfers)
        {
            if (transfer.Status == "CLEARED"
                && await db.JournalEntries.AnyAsync(x => x.PostingKey == $"transfer:{transfer.Id}", ct))
                continue;

            var outcome = await new LedgerService(db).ClearTransferAsync(transfer.BankRef, ct);
            if (outcome is "POSTED" or "ALREADY_CLEARED") cleared++;
        }

        if (cleared > 0) Logger.LogInformation("Cleared {Count} incoming transfers", cleared);
    }
}

/// <summary>Logs alerts for ledger imbalance, unresolved cases and stuck outbox messages.</summary>
public class LedgerMonitor(IServiceScopeFactory scopes, ILogger<LedgerMonitor> logger)
    : PeriodicJob(scopes, logger, TimeSpan.FromSeconds(10))
{
    protected override async Task RunAsync(NeobankDbContext db, CancellationToken ct)
    {
        var unbalanced = await db.JournalLines.GroupBy(l => l.EntryId)
            .Where(g => g.Sum(l => l.AmountCents) != 0).CountAsync(ct);
        if (unbalanced > 0) Logger.LogCritical("{Count} journal entries do not balance", unbalanced);

        var open = await db.Cases.CountAsync(c => c.Status != "RESOLVED", ct);
        if (open > 0) Logger.LogWarning("{Count} unresolved cases", open);

        var cutoff = DateTimeOffset.UtcNow.AddSeconds(-30);
        var stuck = await db.Outbox.CountAsync(o => o.PublishedAt == null && o.CreatedAt < cutoff, ct);
        if (stuck > 0) Logger.LogWarning("{Count} outbox messages older than 30 seconds", stuck);
    }
}
