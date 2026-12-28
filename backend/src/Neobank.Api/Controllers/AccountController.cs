using System.ComponentModel.DataAnnotations;

namespace Neobank.Api.Controllers;

[ApiController, Route("api/account"), Authorize(Roles = Roles.OwnerMerchant)]
public class AccountController(NeobankDbContext db, LedgerService ledger, ICardIssuer issuer) : ControllerBase
{
    public record PaymentRequest([Required] string PayeeName, [Required] string PayeeAccount,
        [Range(1, 1_000_000_000_000)] long AmountCents);

    private Task<Account?> MyAccount(CancellationToken ct)
    {
        var businessId = User.BusinessIdOrNull();
        if (businessId is not { } id) return Task.FromResult<Account?>(null);
        return db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.BusinessId == id, ct);
    }

    private Task<Account?> AccountById(long accountId, CancellationToken ct) =>
        db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == accountId, ct);

    [HttpGet("status")]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        if (User.BusinessIdOrNull() is not { } businessId)
            return Unauthorized("A business_id claim is required for owner account operations.");
        var business = await db.Businesses.AsNoTracking()
            .SingleOrDefaultAsync(b => b.Id == businessId, ct);
        if (business is null) return NotFound("Business not found");

        var account = await MyAccount(ct);
        if (business.KybStatus == "APPROVED" && account is null)
        {
            var card = await issuer.IssueAsync(businessId, ct);
            await ledger.OpenAccountAsync(businessId, card.Token, card.Last4, ct);
            account = await MyAccount(ct);
        }
        return Ok(new
        {
            businessStatus = business.KybStatus,
            accountReady = account is not null,
            accountId = account?.Id
        });
    }

    [HttpGet("balance")]
    public async Task<IActionResult> Balance(CancellationToken ct)
    {
        if (await MyAccount(ct) is not { } account) return NotFound();
        var b = await db.Balances.SingleAsync(x => x.AccountId == account.Id, ct);
        Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
        Response.Headers.Pragma = "no-cache";
        return Ok(new
        {
            account.Currency, account.Status, b.RecordedCents, b.HeldCents, b.PendingPaymentCents,
            b.AvailableCents, b.IncomingPendingCents,
            Explanation = "Available = recorded balance - active card holds - pending payments. " +
                          "Incoming pending money is not included until it clears."
        });
    }

    [HttpGet("history")]
    public async Task<IActionResult> History(CancellationToken ct, int page = 1, int pageSize = 50)
    {
        if (await MyAccount(ct) is not { } account) return NotFound();
        pageSize = Math.Clamp(pageSize, 1, 200);
        return Ok(await db.History.Where(h => h.AccountId == account.Id)
            .OrderByDescending(h => h.EntryId)
            .Skip((Math.Max(page, 1) - 1) * pageSize).Take(pageSize).ToListAsync(ct));
    }

    /// <summary>Each card authorisation with its linked settlement and reversal.</summary>
    [HttpGet("card-timeline")]
    public async Task<IActionResult> CardTimeline(CancellationToken ct)
    {
        if (await MyAccount(ct) is not { } account) return NotFound();
        var balance = await db.Balances.SingleAsync(x => x.AccountId == account.Id, ct);
        var holds = await (from a in db.CardAuthorizations
                           join c in db.Cards on a.CardId equals c.Id
                           where c.AccountId == account.Id
                           orderby a.Id descending
                           select a).Take(100).ToListAsync(ct);
        var ids = holds.Select(h => h.Id.ToString()).ToList();
        var entries = await db.History
            .Where(h => h.AccountId == account.Id && h.EntryType.StartsWith("CARD_") && ids.Contains(h.SourceRef!))
            .ToListAsync(ct);
        return Ok(holds.Select(h => new
        {
            Authorisation = h,
            Entries = entries.Where(e => e.SourceRef == h.Id.ToString()).OrderBy(e => e.EntryId),
            Lifecycle = CardLifecycle(h, balance.RecordedCents,
                entries.Where(e => e.SourceRef == h.Id.ToString()).ToList())
        }));
    }

    private static object[] CardLifecycle(CardAuthorization h, long finalRecordedCents, List<AccountHistory> entries)
    {
        var settlement = entries.Where(e => e.EntryType == "CARD_SETTLEMENT").Sum(e => -e.AmountCents);
        var reversal = entries.Where(e => e.EntryType == "CARD_REVERSAL").Sum(e => e.AmountCents);
        if (settlement == 0 && reversal == 0)
            return
            [
                new { Stage = "Hold placed", RecordedCents = finalRecordedCents,
                        HeldCents = h.Status == "APPROVED" ? h.AmountCents : 0L,
                        AvailableCents = finalRecordedCents - (h.Status == "APPROVED" ? h.AmountCents : 0L) }
            ];
        var holdRecorded = finalRecordedCents - reversal + settlement;
        var settlementRecorded = holdRecorded - settlement;
        var reversalRecorded = settlementRecorded + reversal;

        return
        [
            new { Stage = "Hold placed", RecordedCents = holdRecorded,
            HeldCents = h.AmountCents,
            AvailableCents = holdRecorded - h.AmountCents },
            new { Stage = "Settled", RecordedCents = settlementRecorded,
                HeldCents = 0L, AvailableCents = settlementRecorded },
        new { Stage = reversal >= settlement ? "Reversed" : "Partially reversed", RecordedCents = reversalRecorded,
                HeldCents = 0L, AvailableCents = reversalRecorded }
        ];
    }

    [HttpPost("payments")]
    public async Task<IActionResult> Pay(PaymentRequest r,
        [FromHeader(Name = "Idempotency-Key"), Required] string key, CancellationToken ct)
    {
        if (await MyAccount(ct) is not { } account) return NotFound();
        var id = await ledger.CreatePaymentAsync(account.Id, key, r.PayeeName, r.PayeeAccount, r.AmountCents, ct);
        var payment = await db.Payments.AsNoTracking().SingleAsync(p => p.Id == id, ct);
        return Accepted($"/api/account/payments/{id}", payment);
    }

    [HttpGet("payments")]
    public async Task<IActionResult> Payments(CancellationToken ct)
    {
        if (await MyAccount(ct) is not { } account) return NotFound();
        return Ok(await db.Payments.Where(p => p.AccountId == account.Id)
            .OrderByDescending(p => p.Id).Take(100).ToListAsync(ct));
    }

    public record CardPaymentRequest([Range(1, 999999999999)] long AccountId, [Required] string Merchant,
        [Range(1, 1_000_000_000_000)] long AmountCents, string? Reference);

    [HttpPost("card-payments")]
    public async Task<IActionResult> CreateCardPayment(CardPaymentRequest r, CancellationToken ct)
    {
        if (await AccountById(r.AccountId, ct) is not { } account) return NotFound();
        var reference = string.IsNullOrWhiteSpace(r.Reference)
            ? $"CARD-{Guid.NewGuid():N}"
            : r.Reference.Trim();
        var outcome = await ledger.CreateCardPaymentAsync(account.Id,
            $"AUTH-{reference}", r.AmountCents, r.Merchant.Trim(), ct);
        return Ok(new { reference, outcome });
    }

    [HttpGet("card-payments")]
    public async Task<IActionResult> CardPayments(CancellationToken ct, [FromQuery] long? accountId)
    {
        Account? account;
        if (accountId.HasValue)
            account = await AccountById(accountId.Value, ct);
        else
            account = await MyAccount(ct);
        if (account is null) return NotFound();
        return Ok(await (from authorization in db.CardAuthorizations
                         join card in db.Cards on authorization.CardId equals card.Id
                         where card.AccountId == account.Id
                         orderby authorization.Id descending
                         select authorization).Take(100).ToListAsync(ct));
    }
}
