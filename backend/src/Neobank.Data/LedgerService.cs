using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Neobank.Data;

/// <summary>A business rule was broken. The API returns it as 422.</summary>
public class BankRuleException(string message) : Exception(message);

/// <summary>
/// All money movement. Each operation is one transaction (joining the caller's if there is one)
/// and locks the account row before reading balances or state.
/// </summary>
public class LedgerService(NeobankDbContext db)
{
    // ---------- Accounts ----------
    public Task<long> OpenAccountAsync(long businessId, string token, string last4, CancellationToken ct = default) =>
        InTransaction(async () =>
        {
            if (!await db.Businesses.AnyAsync(b => b.Id == businessId && b.KybStatus == "APPROVED", ct))
                throw new BankRuleException($"Business {businessId} has not passed KYB");

            var existingAccount = await db.Accounts.AsNoTracking()
                .SingleOrDefaultAsync(a => a.BusinessId == businessId, ct);
            if (existingAccount is not null)
            {
                if (!await db.Cards.AnyAsync(c => c.AccountId == existingAccount.Id, ct))
                {
                    db.Cards.Add(new Card { AccountId = existingAccount.Id, ProcessorToken = token, Last4 = last4 });
                    await db.SaveChangesAsync(ct);
                }
                return existingAccount.Id;
            }

            var ledger = new LedgerAccount { Code = $"CUSTOMER:{businessId}", Kind = "CUSTOMER" };
            var existingLedger = await db.LedgerAccounts.AsNoTracking()
                .SingleOrDefaultAsync(l => l.Code == ledger.Code, ct);
            if (existingLedger is null)
            {
                db.LedgerAccounts.Add(ledger);
                await db.SaveChangesAsync(ct);
            }
            else
            {
                ledger = existingLedger;
            }
            var account = new Account { BusinessId = businessId, LedgerAccountId = ledger.Id };
            db.Accounts.Add(account);
            await db.SaveChangesAsync(ct);
            db.Cards.Add(new Card { AccountId = account.Id, ProcessorToken = token, Last4 = last4 });
            await db.SaveChangesAsync(ct);
            return account.Id;
        }, ct);

    // ---------- Cards ----------
    public Task<string> AuthorizeCardAsync(string token, string authRef, long amount, string merchant, CancellationToken ct = default) =>
        InTransaction(async () =>
        {
            var card = await db.Cards.AsNoTracking().SingleOrDefaultAsync(c => c.ProcessorToken == token, ct);
            if (card is null) return "DECLINED";
            var account = await LockAccount(card.AccountId, ct);

            var old = await db.CardAuthorizations.AsNoTracking().SingleOrDefaultAsync(a => a.AuthRef == authRef, ct);
            if (old is not null)
            {
                if (old.CardId != card.Id || old.AmountCents != amount)
                    throw new BankRuleException($"auth_ref {authRef} reused with different details");
                return old.Status == "DECLINED" ? "DECLINED" : "APPROVED";
            }

            // Re-read the card now that the account is locked.
            var active = await db.Cards.AnyAsync(c => c.Id == card.Id && c.Status == "ACTIVE", ct);
            var status = active && account.Status == "OPEN" && await Available(account.Id, ct) >= amount
                ? "APPROVED" : "DECLINED";
            db.CardAuthorizations.Add(new CardAuthorization
            {
                CardId = card.Id, AuthRef = authRef, Merchant = merchant, AmountCents = amount, Status = status,
                ExpiresAt = DateTimeOffset.UtcNow.AddDays(7)
            });
            await db.SaveChangesAsync(ct);
            return status;
        }, ct);

    public Task<string> SettleApprovedCardAsync(long authorizationId, CancellationToken ct = default) =>
        InTransaction(async () =>
        {
            var authorization = await db.CardAuthorizations.AsNoTracking()
                .SingleOrDefaultAsync(a => a.Id == authorizationId, ct);
            if (authorization is null) return "NOT_FOUND";
            if (authorization.Status != "APPROVED") return "NOT_APPROVED";

            return await SettleCard(authorization.AuthRef, $"WORKER-SETTLE-{authorization.Id}",
                authorization.AmountCents, ct);
        }, ct);

    private async Task<string> SettleCard(string authRef, string settlementRef, long amount, CancellationToken ct)
    {
        var accountId = await AccountOfAuthorisation(authRef, ct);
        if (accountId is null) // POC: park for review, as the original schema did
            return await Flag("SETTLEMENT_WITHOUT_HOLD", settlementRef,
                new { auth_ref = authRef, amount_cents = amount }, ct);

        await LockAccount(accountId.Value, ct);
        var a = await db.CardAuthorizations.AsNoTracking().SingleAsync(x => x.AuthRef == authRef, ct);
        if (a.SettlementRef is not null)
        {
            if (a.SettlementRef != settlementRef || a.SettledCents != amount)
                return await Flag("CONFLICTING_SETTLEMENT", settlementRef,
                    new { auth_ref = authRef, amount_cents = amount }, ct);
            return "ALREADY_SETTLED";
        }

        await Post(accountId.Value, "CARD_SETTLEMENT", $"settle:{a.Id}", -amount, "CARD_CLEARING",
            $"Card purchase: {a.Merchant}", ct, external: settlementRef, source: a.Id.ToString());
        await db.CardAuthorizations.Where(x => x.Id == a.Id).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.Status, "SETTLED")
            .SetProperty(x => x.SettledCents, amount)
            .SetProperty(x => x.SettlementRef, settlementRef), ct);

        if (a.Status != "APPROVED" || amount > a.AmountCents || await Available(accountId.Value, ct) < 0)
            await OpenCaseAsync("SETTLEMENT_REVIEW", settlementRef,
                JsonSerializer.Serialize(new { auth_ref = authRef, previous_status = a.Status }), ct);
        return "POSTED";
    }

    public Task<string> CreateCardPaymentAsync(long accountId, string authRef,
        long amount, string merchant, CancellationToken ct = default) =>
        InTransaction(async () =>
        {
            if (amount <= 0) throw new BankRuleException("Amount must be above zero");
            if (string.IsNullOrWhiteSpace(authRef) || string.IsNullOrWhiteSpace(merchant))
                throw new BankRuleException("Card payment details are required");

            var account = await LockAccount(accountId, ct);
            if (account.Status != "OPEN")
                throw new BankRuleException("Account not open");

            var existing = await db.CardAuthorizations.AsNoTracking()
                .SingleOrDefaultAsync(a => a.AuthRef == authRef, ct);
            if (existing is not null)
            {
                if (existing.AmountCents != amount || existing.Merchant != merchant)
                    throw new BankRuleException("Card payment reference reused with different details");
                return "ALREADY_RECORDED";
            }

            if (await Available(accountId, ct) < amount)
                throw new BankRuleException("Insufficient available funds");

            var card = await db.Cards.SingleAsync(c => c.AccountId == accountId, ct);
            if (card.Status != "ACTIVE")
                throw new BankRuleException("Card not active");
            var authorization = new CardAuthorization
            {
                CardId = card.Id,
                AuthRef = authRef,
                Merchant = merchant,
                AmountCents = amount,
                Status = "APPROVED",
                ExpiresAt = DateTimeOffset.UtcNow.AddDays(7)
            };
            db.CardAuthorizations.Add(authorization);
            await db.SaveChangesAsync(ct);
            return "HOLD_PLACED";
        }, ct);

    private async Task<string> ReverseCard(string authRef, string reversalRef, long amount, CancellationToken ct)
    {
        CardAuthorization? a = null;
        var accountId = await AccountOfAuthorisation(authRef, ct);
        if (accountId is not null)
        {
            await LockAccount(accountId.Value, ct);
            a = await db.CardAuthorizations.AsNoTracking().SingleAsync(x => x.AuthRef == authRef, ct);
            if (await db.JournalEntries.AnyAsync(j => j.EntryType == "CARD_REVERSAL"
                && j.ExternalRef == reversalRef, ct)) return "ALREADY_REVERSED";
        }
        if (a is null || a.Status is not ("SETTLED" or "REVERSED")
            || a.SettledCents is null || amount > a.SettledCents)
            return await Flag("UNMATCHED_REVERSAL", reversalRef,
                new { auth_ref = authRef, amount_cents = amount }, ct);
        if (a.Status == "REVERSED")
            return await Flag("UNMATCHED_REVERSAL", reversalRef,
                new { auth_ref = authRef, amount_cents = amount, status = a.Status }, ct);

        var sourceRef = a.Id.ToString();
        var original = await db.JournalEntries
            .Where(j => j.EntryType == "CARD_SETTLEMENT" && j.SourceRef == sourceRef)
            .Select(j => j.Id).SingleAsync(ct);
        var reversedCents = await db.JournalEntries
            .Where(j => j.EntryType == "CARD_REVERSAL" && j.SourceRef == sourceRef)
            .Join(db.History, j => j.Id, h => h.EntryId, (j, h) => h.AmountCents)
            .SumAsync(x => (long?)x, ct) ?? 0;
        if (reversedCents + amount > a.SettledCents)
            return await Flag("UNMATCHED_REVERSAL", reversalRef,
                new { auth_ref = authRef, amount_cents = amount, settled_cents = a.SettledCents,
                    reversed_cents = reversedCents }, ct);
        var cumulativeReversal = reversedCents + amount;
        await Post(accountId!.Value, "CARD_REVERSAL", $"reverse:{a.Id}:{reversalRef}", amount, "CARD_CLEARING",
            $"Reversal: {a.Merchant}", ct, external: reversalRef, source: sourceRef,
            reverses: cumulativeReversal == a.SettledCents ? original : null);
        if (cumulativeReversal == a.SettledCents)
            await db.CardAuthorizations.Where(x => x.Id == a.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "REVERSED"), ct);
        return "POSTED";
    }

    public async Task<long> ExpireHoldsAsync(CancellationToken ct = default) =>
        await db.CardAuthorizations
            .Where(a => a.Status == "APPROVED" && a.ExpiresAt < DateTimeOffset.UtcNow)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, "EXPIRED"), ct);

    // ---------- Incoming transfers ----------
    private async Task<string> ReceiveTransfer(long accountId, string bankRef, long amount, CancellationToken ct)
    {
        var existing = await db.IncomingTransfers.AsNoTracking()
            .SingleOrDefaultAsync(x => x.BankRef == bankRef, ct);
        if (existing is not null)
        {
            if (existing.AccountId != accountId || existing.AmountCents != amount)
                throw new BankRuleException("Transfer reference reused with different details");
            return "ALREADY_RECORDED";
        }
        db.IncomingTransfers.Add(new IncomingTransfer
        {
            AccountId = accountId, BankRef = bankRef, AmountCents = amount, Status = "PENDING"
        });
        await db.SaveChangesAsync(ct);
        return "PENDING";
    }

    private async Task<string> ClearTransfer(string bankRef, CancellationToken ct)
    {
        var t = await db.IncomingTransfers.AsNoTracking()
            .SingleOrDefaultAsync(x => x.BankRef == bankRef, ct);
        if (t is null) return await Flag("UNKNOWN_TRANSFER", bankRef, new { }, ct);
        if (t.Status == "CLEARED") return "ALREADY_CLEARED";

        await LockAccount(t.AccountId, ct);
        await Post(t.AccountId, "INCOMING_TRANSFER", $"transfer:{t.Id}", t.AmountCents, "BANK_CLEARING",
            "Incoming transfer", ct, external: bankRef, source: t.Id.ToString());
        await db.IncomingTransfers.Where(x => x.Id == t.Id).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.Status, "CLEARED")
            .SetProperty(x => x.ClearedAt, DateTimeOffset.UtcNow), ct);
        return "POSTED";
    }

    public Task<string> ClearTransferAsync(string bankRef, CancellationToken ct = default) =>
        InTransaction(async () =>
        {
            var transfer = await db.IncomingTransfers.AsNoTracking()
                .SingleOrDefaultAsync(x => x.BankRef == bankRef, ct);
            if (transfer is null) return await Flag("UNKNOWN_TRANSFER", bankRef, new { }, ct);
            if (transfer.Status == "CLEARED")
            {
                var postingKey = $"transfer:{transfer.Id}";
                if (await db.JournalEntries.AnyAsync(x => x.PostingKey == postingKey, ct))
                    return "ALREADY_CLEARED";

                await LockAccount(transfer.AccountId, ct);
                await Post(transfer.AccountId, "INCOMING_TRANSFER", postingKey, transfer.AmountCents,
                    "BANK_CLEARING", "Incoming transfer", ct,
                    external: transfer.BankRef, source: transfer.Id.ToString());
                return "POSTED";
            }

            return await ClearTransfer(bankRef, ct);
        }, ct);

    public Task<string> CreateStripeFundingPendingAsync(long accountId, string bankRef, long amountCents,
        CancellationToken ct = default) =>
        InTransaction(async () =>
        {
            await LockAccount(accountId, ct);
            var existing = await db.IncomingTransfers.AsNoTracking()
                .SingleOrDefaultAsync(x => x.BankRef == bankRef, ct);
            if (existing is not null)
            {
                if (existing.AccountId != accountId || existing.AmountCents != amountCents)
                    throw new BankRuleException("Stripe funding reference reused with different details");
                return "ALREADY_RECORDED";
            }
            db.IncomingTransfers.Add(new IncomingTransfer
            {
                AccountId = accountId, BankRef = bankRef, AmountCents = amountCents, Status = "PENDING"
            });
            await db.SaveChangesAsync(ct);
            return "PENDING";
        }, ct);

    public Task<string> ClearStripeFundingAsync(string bankRef, long amountCents, CancellationToken ct = default) =>
        InTransaction(async () =>
        {
            var transfer = await db.IncomingTransfers.AsNoTracking()
                .SingleOrDefaultAsync(x => x.BankRef == bankRef, ct);
            if (transfer is null) return await Flag("UNKNOWN_STRIPE_FUNDING", bankRef,
                new { amount_cents = amountCents }, ct);
            if (transfer.AmountCents != amountCents)
                return await Flag("STRIPE_FUNDING_AMOUNT_MISMATCH", bankRef,
                    new { expected_cents = transfer.AmountCents, received_cents = amountCents }, ct);
            return await ClearTransfer(bankRef, ct);
        }, ct);

    // ---------- Payments ----------
    public Task<long> CreatePaymentAsync(long accountId, string key, string payee, string payeeAccount, long amount, CancellationToken ct = default) =>
        InTransaction(async () =>
        {
            if (amount <= 0) throw new BankRuleException("Amount must be above zero");
            var account = await LockAccount(accountId, ct);

            var old = await db.Payments.AsNoTracking()
                .SingleOrDefaultAsync(p => p.AccountId == accountId && p.IdempotencyKey == key, ct);
            if (old is not null)
            {
                if (old.AmountCents != amount || old.PayeeName != payee || old.PayeeAccount != payeeAccount)
                    throw new BankRuleException("Idempotency key reused with a different request");
                return old.Id;
            }

            if (account.Status != "OPEN" || await Available(accountId, ct) < amount)
                throw new BankRuleException("Insufficient available funds or account not open");

            var payment = new Payment
            {
                AccountId = accountId, IdempotencyKey = key, PayeeName = payee,
                PayeeAccount = payeeAccount, AmountCents = amount
            };
            db.Payments.Add(payment);
            await db.SaveChangesAsync(ct);
            db.Outbox.Add(new OutboxMessage
            {
                Topic = "payment.submit",
                Payload = JsonSerializer.Serialize(new { payment_id = payment.Id })
            });
            await db.SaveChangesAsync(ct);
            return payment.Id;
        }, ct);

    private async Task<string> UpdatePayment(long paymentId, string status, CancellationToken ct)
    {
        var p = await db.Payments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == paymentId, ct);
        if (p is null) return await Flag("UNKNOWN_PAYMENT", paymentId.ToString(), new { }, ct);
        await LockAccount(p.AccountId, ct);
        p = await db.Payments.AsNoTracking().SingleAsync(x => x.Id == paymentId, ct);
        if (p.Status == status) return "NO_CHANGE";

        if (p.Status == "PENDING" && status == "COMPLETED")
        {
            await Post(p.AccountId, "PAYMENT", $"payment:{p.Id}", -p.AmountCents, "BANK_CLEARING",
                $"Payment to {p.PayeeName}", ct, external: $"PAY-{p.Id}", source: p.Id.ToString());
        }
        else if (p.Status == "COMPLETED" && status == "RETURNED")
        {
            var postingKey = $"payment:{p.Id}";
            var original = await db.JournalEntries.Where(j => j.PostingKey == postingKey)
                .Select(j => j.Id).SingleAsync(ct);
            await Post(p.AccountId, "PAYMENT_RETURN", $"return:{p.Id}", p.AmountCents, "BANK_CLEARING",
                $"Returned payment from {p.PayeeName}", ct,
                external: $"RET-{p.Id}", source: p.Id.ToString(), reverses: original);
        }
        else if (!(p.Status == "PENDING" && status is "RETURNED" or "REJECTED"))
        {
            return await Flag("INVALID_PAYMENT_TRANSITION", p.Id.ToString(),
                new { from = p.Status, to = status }, ct);
        }

        await db.Payments.Where(x => x.Id == p.Id).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.Status, status)
            .SetProperty(x => x.UpdatedAt, DateTimeOffset.UtcNow), ct);
        return status;
    }

    // ---------- Events: inbox and effect commit together ----------
    public Task<string> ProcessEventAsync(string provider, string eventId, string type, string payload, CancellationToken ct = default) =>
        InTransaction(async () =>
        {
            var inserted = await db.Database.ExecuteSqlAsync($"""
                INSERT INTO neobank.inbound_event (provider, event_id, event_type, payload)
                VALUES ({provider}, {eventId}, {type}, {payload}::jsonb) ON CONFLICT DO NOTHING
                """, ct);
            var thisEvent = db.InboundEvents.Where(e => e.Provider == provider && e.EventId == eventId);

            if (inserted == 0)
            {
                await thisEvent.ExecuteUpdateAsync(s => s
                    .SetProperty(e => e.DeliveryCount, e => e.DeliveryCount + 1)
                    .SetProperty(e => e.LastReceivedAt, DateTimeOffset.UtcNow), ct);
                var same = (await db.Database.SqlQuery<bool>($"""
                    SELECT (payload = {payload}::jsonb AND event_type = {type}) AS "Value"
                    FROM neobank.inbound_event WHERE provider = {provider} AND event_id = {eventId}
                    """).ToListAsync(ct)).Single();
                if (same) return "DUPLICATE_IGNORED";
                await OpenCaseAsync("EVENT_PAYLOAD_CONFLICT", $"{provider}:{eventId}", payload, ct);
                return "EXCEPTION";
            }

            var outcome = await Dispatch(provider, eventId, type, payload, ct);
            await thisEvent.ExecuteUpdateAsync(s => s.SetProperty(e => e.Outcome, outcome), ct);
            return outcome;
        }, ct);

    private async Task<string> Dispatch(string provider, string eventId, string type, string payload, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(payload);
        string Text(string name) =>
            doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null
                ? v.ToString()
                : throw new BankRuleException($"Event is missing {name}");
        long Number(string name) =>
            long.TryParse(Text(name), out var n) ? n : throw new BankRuleException($"{name} must be a whole number");
        long Amount()
        {
            var n = Number("amount_cents");
            return n > 0 ? n : throw new BankRuleException("amount_cents must be above zero");
        }

        switch (type)
        {
            case "card.settled": return await SettleCard(Text("auth_ref"), Text("settlement_ref"), Amount(), ct);
            case "card.settlement_reversed": return await ReverseCard(Text("auth_ref"), Text("reversal_ref"), Amount(), ct);
            case "transfer.received": return await ReceiveTransfer(Number("account_id"), Text("bank_ref"), Amount(), ct);
            case "transfer.cleared": return await ClearTransfer(Text("bank_ref"), ct);
            case "payment.completed": return await UpdatePayment(Number("payment_id"), "COMPLETED", ct);
            case "payment.returned": return await UpdatePayment(Number("payment_id"), "RETURNED", ct);
            case "payment.rejected": return await UpdatePayment(Number("payment_id"), "REJECTED", ct);
            default:
                await OpenCaseAsync("UNKNOWN_EVENT_TYPE", $"{provider}:{eventId}", payload, ct);
                return "EXCEPTION";
        }
    }

    // ---------- Operations ----------
    public Task<long> ApproveCorrectionAsync(long correctionId, long approverId, CancellationToken ct = default) =>
        InTransaction(async () =>
        {
            if (!await db.Users.AnyAsync(u => u.Id == approverId && u.Role == "OPS_APPROVER", ct))
                throw new BankRuleException($"User {approverId} is not an approver");

            var c = (await db.Corrections
                .FromSql($"SELECT * FROM neobank.correction WHERE id = {correctionId} FOR UPDATE")
                .AsNoTracking().ToListAsync(ct)).SingleOrDefault();
            if (c is null || c.Status != "PROPOSED") throw new BankRuleException("Correction is not awaiting approval");
            if (c.ProposedBy == approverId) throw new BankRuleException("A different person must approve");

            await LockAccount(c.AccountId, ct);
            var entryId = await Post(c.AccountId, "CORRECTION", $"correction:{c.Id}", c.AmountCents, "ADJUSTMENT",
                c.Reason, ct, source: c.Id.ToString());
            await db.Corrections.Where(x => x.Id == c.Id).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, "POSTED")
                .SetProperty(x => x.ApprovedBy, approverId), ct);
            await db.Cases.Where(x => x.Id == c.CaseId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "RESOLVED"), ct);
            db.AuditLogs.Add(new AuditLog
            {
                Actor = approverId.ToString(), Action = "APPROVE_CORRECTION", SubjectRef = c.Id.ToString()
            });
            await db.SaveChangesAsync(ct);
            return entryId;
        }, ct);

    /// <summary>Raises a case for each difference between an imported file and the ledger.</summary>
    public Task<long> ReconcileAsync(string file, CancellationToken ct = default) =>
        InTransaction(async () =>
        {
            var records = await db.ExternalRecords.AsNoTracking().Where(r => r.SourceFile == file).ToListAsync(ct);
            if (records.Count == 0) return 0L;

            var external = records.GroupBy(r => (Type: r.RecordType, Ref: r.ExternalRef))
                .ToDictionary(g => g.Key, g => (Amount: g.Sum(x => x.AmountCents), Copies: g.Count()));
            var types = records.Select(r => r.RecordType).Distinct().ToList();
            var refs = records.Select(r => r.ExternalRef).Distinct().ToList();
            var from = new DateTimeOffset(records.Min(r => r.RecordDate).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            var to = new DateTimeOffset(records.Max(r => r.RecordDate).AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

            var rows = await db.JournalEntries
                .Join(db.History, e => e.Id, h => h.EntryId, (e, h) => new { e.EntryType, e.ExternalRef, e.CreatedAt, h.AmountCents })
                .Where(x => types.Contains(x.EntryType)
                    && x.ExternalRef != null
                    && ((x.CreatedAt >= from && x.CreatedAt < to) || refs.Contains(x.ExternalRef)))
                .Select(x => new { x.EntryType, x.ExternalRef, x.AmountCents })
                .ToListAsync(ct);
            var ledger = rows.ToLookup(x => (Type: x.EntryType, Ref: x.ExternalRef!), x => x.AmountCents);

            long differences = 0;
            foreach (var key in external.Keys.Union(ledger.Select(g => g.Key)))
            {
                long? theirs = external.TryGetValue(key, out var match) ? match.Amount : null;
                foreach (var ours in ledger[key].Select(v => (long?)v).DefaultIfEmpty(null))
                {
                    var problem = ours is null ? "MISSING_INTERNAL"
                        : theirs is null ? "MISSING_EXTERNAL"
                        : match.Copies > 1 ? "DUPLICATE_EXTERNAL"
                        : theirs != ours ? "AMOUNT_MISMATCH"
                        : null;
                    if (problem is null) continue;

                    var alreadyCorrected = await (from o in db.Cases
                                                  join c in db.Corrections on o.Id equals c.CaseId
                                                  where o.SubjectRef == key.Ref && o.CaseType == problem && c.Status == "POSTED"
                                                  select c.Id).AnyAsync(ct);
                    if (alreadyCorrected) continue;

                    await OpenCaseAsync(problem, key.Ref, JsonSerializer.Serialize(new
                        { file, type = key.Type, external_cents = theirs, internal_cents = ours }), ct);
                    differences++;
                }
            }
            return differences;
        }, ct);

    /// <summary>Does nothing if the same case is already open.</summary>
    public Task OpenCaseAsync(string type, string subject, string detailsJson, CancellationToken ct = default) =>
        db.Database.ExecuteSqlAsync($"""
            INSERT INTO neobank.ops_case (case_type, subject_ref, details)
            VALUES ({type}, {subject}, {detailsJson}::jsonb) ON CONFLICT DO NOTHING
            """, ct);

    // ---------- Helpers ----------
    private async Task<T> InTransaction<T>(Func<Task<T>> work, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null) return await work();

        db.ChangeTracker.Clear(); // drop anything left by an earlier failed operation
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var result = await work();
        await tx.CommitAsync(ct);
        return result;
    }

    private async Task<Account> LockAccount(long accountId, CancellationToken ct) =>
        await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == accountId, ct)
        ?? throw new BankRuleException($"Unknown account {accountId}");

    private Task<long> Available(long accountId, CancellationToken ct) =>
        db.Balances.Where(b => b.AccountId == accountId).Select(b => b.AvailableCents).SingleAsync(ct);

    private Task<long?> AccountOfAuthorisation(string authRef, CancellationToken ct) =>
        (from a in db.CardAuthorizations
         join c in db.Cards on a.CardId equals c.Id
         where a.AuthRef == authRef
         select (long?)c.AccountId).SingleOrDefaultAsync(ct);

    private async Task<string> Flag(string type, string subject, object details, CancellationToken ct)
    {
        await OpenCaseAsync(type, subject, JsonSerializer.Serialize(details), ct);
        return "EXCEPTION";
    }

    /// <summary>Writes a balanced entry: the customer line and the opposite contra line.</summary>
    private async Task<long> Post(long accountId, string type, string postingKey, long amount, string contra,
        string description, CancellationToken ct, string? external = null, string? source = null, long? reverses = null)
    {
        var customer = await db.Accounts.Where(a => a.Id == accountId).Select(a => a.LedgerAccountId).SingleAsync(ct);
        var other = await db.LedgerAccounts.SingleOrDefaultAsync(l => l.Code == contra, ct);
        if (other is null)
        {
            other = new LedgerAccount { Code = contra, Kind = ContraKind(contra) };
            db.LedgerAccounts.Add(other);
            await db.SaveChangesAsync(ct);
        }

        var entry = new JournalEntry
        {
            AccountId = accountId, EntryType = type, PostingKey = postingKey, ExternalRef = external,
            SourceRef = source, ReversesEntryId = reverses, Description = description
        };
        db.JournalEntries.Add(entry);
        await db.SaveChangesAsync(ct);
        db.JournalLines.AddRange(
            new JournalLine { EntryId = entry.Id, LedgerAccountId = customer, AmountCents = amount },
            new JournalLine { EntryId = entry.Id, LedgerAccountId = other.Id, AmountCents = -amount });
        await db.SaveChangesAsync(ct);
        return entry.Id;
    }

    private static string ContraKind(string contra) => contra switch
    {
        "CARD_CLEARING" => "CARD_CLEARING",
        "BANK_CLEARING" => "BANK_CLEARING",
        "ADJUSTMENT" => "ADJUSTMENT",
        _ => "ADJUSTMENT"
    };
}
