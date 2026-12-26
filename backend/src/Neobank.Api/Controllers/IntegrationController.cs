using System.Text.Json;
using Npgsql;

namespace Neobank.Api.Controllers;

[ApiController, Route("api/integration"), AllowAnonymous] // authenticated by signature
public class IntegrationController(LedgerService ledger, SignatureVerifier signer) : ControllerBase
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public record AuthorisationRequest(string CardToken, string AuthRef, long AmountCents, string Merchant);
    public record EventEnvelope(string EventId, string Type, JsonElement Data);

    [HttpPost("card-authorisations")]
    public async Task<IActionResult> Authorise(CancellationToken ct)
    {
        if (await signer.ReadVerifiedBodyAsync(Request, "processor") is not { } body) return Unauthorized();
        var r = Parse<AuthorisationRequest>(body);
        if (r is null || r.AmountCents <= 0 || string.IsNullOrWhiteSpace(r.CardToken)
            || string.IsNullOrWhiteSpace(r.AuthRef) || string.IsNullOrWhiteSpace(r.Merchant))
            return BadRequest("Invalid authorisation request");

        // Any database failure surfaces as an error, never as an approval (fail closed).
        var decision = await ledger.AuthorizeCardAsync(r.CardToken, r.AuthRef, r.AmountCents, r.Merchant, ct);
        return Ok(new { r.AuthRef, decision });
    }

    [HttpPost("events/{provider}")]
    public async Task<IActionResult> Receive(string provider, CancellationToken ct)
    {
        if (provider is not ("processor" or "bank")) return NotFound();
        if (await signer.ReadVerifiedBodyAsync(Request, provider) is not { } body) return Unauthorized();

        var e = Parse<EventEnvelope>(body);
        if (e is null || string.IsNullOrWhiteSpace(e.EventId) || string.IsNullOrWhiteSpace(e.Type)
            || e.Data.ValueKind != JsonValueKind.Object)
            return BadRequest("Invalid event");

        var fromCard = e.Type.StartsWith("card.");
        var fromBank = e.Type.StartsWith("transfer.") || e.Type.StartsWith("payment.");
        if ((fromCard && provider != "processor") || (fromBank && provider != "bank")) return Forbid403();

        if (e.Data.TryGetProperty("amount_cents", out var amount)
            && !(amount.ValueKind == JsonValueKind.Number && amount.TryGetInt64(out var value) && value > 0))
            return BadRequest("amount_cents must be a positive integer");

        var payload = e.Data.GetRawText();
        try
        {
            var outcome = await ledger.ProcessEventAsync(provider, e.EventId, e.Type, payload, ct);
            return Ok(new { e.EventId, outcome });
        }
        catch (Exception ex) when (ex is BankRuleException or DbUpdateException or PostgresException)
        {
            // The inbox row rolled back with the effect, so keep the raw event on a case.
            await ledger.OpenCaseAsync("EVENT_PROCESSING_FAILED", $"{provider}:{e.EventId}",
                JsonSerializer.Serialize(new { e.Type, payload, error = ex.GetBaseException().Message }), ct);
            throw;
        }
    }

    private ObjectResult Forbid403() => Problem("Event type not allowed for this provider", statusCode: 403);

    private static T? Parse<T>(string body) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(body, Json); }
        catch (JsonException) { return null; }
    }
}
