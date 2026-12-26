using Stripe;
using Stripe.Checkout;

namespace Neobank.Api.Controllers;

[ApiController]
[Route("api/account/funding")]
[Authorize(Roles = Roles.Owner)]
public class StripeFundingController(NeobankDbContext db, LedgerService ledger,
    IConfiguration config) : ControllerBase
{
    public record CheckoutRequest(long AmountCents);

    [HttpPost("checkout")]
    public async Task<IActionResult> Checkout([FromBody] CheckoutRequest request, CancellationToken ct)
    {
        if (request.AmountCents < 50)
            return BadRequest("Funding amount must be at least 50 cents.");

        var businessId = User.BusinessId();
        var account = await db.Accounts.AsNoTracking()
            .SingleOrDefaultAsync(a => a.BusinessId == businessId, ct);
        if (account is null) return NotFound();

        var secretKey = config["Stripe:SecretKey"];
        if (string.IsNullOrWhiteSpace(secretKey))
            return Problem("Stripe is not configured.", statusCode: 503);

        StripeConfiguration.ApiKey = secretKey;
        var bankRef = $"stripe:{Guid.NewGuid():N}";
        var options = new SessionCreateOptions
        {
            Mode = "payment",
            Currency = "usd",
            SuccessUrl = config["Stripe:SuccessUrl"] ?? "http://localhost:5173/funding?funding=success",
            CancelUrl = config["Stripe:CancelUrl"] ?? "http://localhost:5173/funding?funding=cancelled",
            LineItems =
            [
                new SessionLineItemOptions
                {
                    Quantity = 1,
                    PriceData = new SessionLineItemPriceDataOptions
                    {
                        Currency = "usd",
                        UnitAmount = request.AmountCents,
                        ProductData = new SessionLineItemPriceDataProductDataOptions
                        {
                            Name = "Account funding"
                        }
                    }
                }
            ],
            Metadata = new Dictionary<string, string>
            {
                ["account_id"] = account.Id.ToString(),
                ["bank_ref"] = bankRef
            }
        };

        var session = await new SessionService().CreateAsync(options, cancellationToken: ct);
        await ledger.CreateStripeFundingPendingAsync(account.Id, bankRef, request.AmountCents, ct);
        return Ok(new { url = session.Url, sessionId = session.Id, bankRef });
    }
}

[ApiController]
[Route("api/stripe")]
[AllowAnonymous]
public class StripeWebhookController(LedgerService ledger, IConfiguration config) : ControllerBase
{
    [HttpPost("webhook")]
    public async Task<IActionResult> Webhook(CancellationToken ct)
    {
        using var reader = new StreamReader(Request.Body);
        var payload = await reader.ReadToEndAsync(ct);
        var signature = Request.Headers["Stripe-Signature"].ToString();
        var webhookSecret = config["Stripe:WebhookSecret"];
        if (string.IsNullOrWhiteSpace(webhookSecret))
            return Problem("Stripe webhook is not configured.", statusCode: 503);

        Event stripeEvent;
        try
        {
            StripeConfiguration.ApiKey = config["Stripe:SecretKey"];
            stripeEvent = EventUtility.ConstructEvent(payload, signature, webhookSecret);
        }
        catch (Exception ex) when (ex is StripeException)
        {
            return BadRequest();
        }

        if (stripeEvent.Type is "checkout.session.completed" or "checkout.session.async_payment_succeeded")
        {
            if (stripeEvent.Data.Object is not Session session ||
                !session.Metadata.TryGetValue("bank_ref", out var bankRef))
                return BadRequest();

            var amountCents = session.AmountTotal ?? 0;
            if (session.Currency?.ToLowerInvariant() != "usd" || amountCents <= 0)
                return BadRequest();

            await ledger.ClearStripeFundingAsync(bankRef, amountCents, ct);
        }
        return Ok();
    }
}
