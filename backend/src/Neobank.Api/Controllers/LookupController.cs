namespace Neobank.Api.Controllers;
using System.Text.Json;

/// <summary>Read-only lists used by the web app.</summary>
[ApiController, Route("api")]
public class LookupController(NeobankDbContext db) : ControllerBase
{
    [HttpGet("onboarding/applications"), Authorize(Roles = Roles.Ops)]
    public async Task<IActionResult> Applications(CancellationToken ct) =>
        Ok(await db.Businesses.Where(b => b.KybStatus == "PENDING").OrderBy(b => b.Id).Take(200).ToListAsync(ct));

    [HttpGet("ops/accounts"), Authorize(Roles = Roles.OpsMerchant)]
    public async Task<IActionResult> Accounts(CancellationToken ct)
    {
        var query = from a in db.Accounts
                    join b in db.Businesses on a.BusinessId equals b.Id
                    select new { AccountId = a.Id, b.LegalName, BusinessId = b.Id };

        return Ok(await query
            .OrderBy(x => x.LegalName)
            .Select(x => new { Id = x.AccountId, x.LegalName })
            .ToListAsync(ct));
    }

    [HttpGet("ops/corrections"), Authorize(Roles = Roles.Ops)]
    public async Task<IActionResult> Corrections(CancellationToken ct) =>
        Ok(await db.Corrections.OrderByDescending(c => c.Id).Take(100).ToListAsync(ct));

    [HttpGet("ops/events"), Authorize(Roles = Roles.Ops)]
    public async Task<IActionResult> Events(CancellationToken ct)
    {
        var events = await db.InboundEvents
            .OrderByDescending(e => e.LastReceivedAt)
            .ToListAsync(ct);

        var authRefs = new HashSet<string>(StringComparer.Ordinal);
        var paymentIds = new HashSet<long>();
        var accountIds = new HashSet<long>();
        foreach (var ev in events)
        {
            try
            {
                using var doc = JsonDocument.Parse(ev.Payload);
                var root = doc.RootElement;
                if (root.TryGetProperty("auth_ref", out var authRef))
                    authRefs.Add(authRef.GetString() ?? "");
                if (root.TryGetProperty("payment_id", out var paymentId)
                    && paymentId.TryGetInt64(out var pid))
                    paymentIds.Add(pid);
                if (root.TryGetProperty("account_id", out var accountId)
                    && accountId.TryGetInt64(out var aid))
                    accountIds.Add(aid);
            }
            catch (JsonException) { }
        }

        var cardAccounts = await (from authorization in db.CardAuthorizations
                                  join card in db.Cards on authorization.CardId equals card.Id
                                  join account in db.Accounts on card.AccountId equals account.Id
                                  join business in db.Businesses on account.BusinessId equals business.Id
                                  where authRefs.Contains(authorization.AuthRef)
                                  select new
                                  {
                                      authorization.AuthRef,
                                      AccountId = account.Id,
                                      account.Currency,
                                      business.LegalName
                                  }).ToListAsync(ct);
        var paymentAccounts = await (from payment in db.Payments
                                     join account in db.Accounts on payment.AccountId equals account.Id
                                     join business in db.Businesses on account.BusinessId equals business.Id
                                     where paymentIds.Contains(payment.Id)
                                     select new
                                     {
                                         payment.Id,
                                         payment.AmountCents,
                                         AccountId = account.Id,
                                         account.Currency,
                                         business.LegalName
                                     }).ToListAsync(ct);
        var transferAccounts = await (from account in db.Accounts
                                      join business in db.Businesses on account.BusinessId equals business.Id
                                      where accountIds.Contains(account.Id)
                                      select new
                                      {
                                          AccountId = account.Id,
                                          account.Currency,
                                          business.LegalName
                                      }).ToListAsync(ct);

        var cardsByAuth = cardAccounts.ToDictionary(x => x.AuthRef);
        var paymentsById = paymentAccounts.ToDictionary(x => x.Id);
        var transfersById = transferAccounts.ToDictionary(x => x.AccountId);
        var rows = new List<object>();
        foreach (var ev in events)
        {
            long? amount = null;
            long? accountId = null;
            string? accountName = null;
            string? currency = null;
            try
            {
                using var doc = JsonDocument.Parse(ev.Payload);
                var root = doc.RootElement;
                if (root.TryGetProperty("amount_cents", out var amountElement)
                    && amountElement.TryGetInt64(out var payloadAmount))
                    amount = payloadAmount;
                if (root.TryGetProperty("auth_ref", out var authElement)
                    && cardsByAuth.TryGetValue(authElement.GetString() ?? "", out var card))
                {
                    accountId = card.AccountId;
                    accountName = card.LegalName;
                    currency = card.Currency;
                }
                if (root.TryGetProperty("payment_id", out var paymentElement)
                    && paymentElement.TryGetInt64(out var pid)
                    && paymentsById.TryGetValue(pid, out var payment))
                {
                    accountId = payment.AccountId;
                    accountName = payment.LegalName;
                    currency = payment.Currency;
                    amount ??= payment.AmountCents;
                }
                if (root.TryGetProperty("account_id", out var accountElement)
                    && accountElement.TryGetInt64(out var aid)
                    && transfersById.TryGetValue(aid, out var transfer))
                {
                    accountId = transfer.AccountId;
                    accountName = transfer.LegalName;
                    currency = transfer.Currency;
                }
            }
            catch (JsonException) { }

            rows.Add(new
            {
                Provider = ev.Provider,
                ev.EventId,
                ev.EventType,
                ev.Outcome,
                ev.DeliveryCount,
                ev.LastReceivedAt,
                ev.Payload,
                AccountId = accountId,
                AccountName = accountName,
                AmountCents = amount,
                Currency = currency
            });
        }
        return Ok(rows);
    }
}
