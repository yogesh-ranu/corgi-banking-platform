using System.ComponentModel.DataAnnotations;

namespace Neobank.Api.Controllers;

[ApiController, Route("api/onboarding")]
public class OnboardingController(NeobankDbContext db, LedgerService ledger, ICardIssuer issuer) : ControllerBase
{
    public record ApplyRequest([Required] string LegalName, [Required] string RegistrationNo, [Required, EmailAddress] string OwnerEmail, [Required] string Password);
    public record KybDecision(bool Approved, [Required] string Reason);

    [HttpPost("applications"), AllowAnonymous]
    public async Task<IActionResult> Apply(ApplyRequest r, CancellationToken ct)
    {
        var password = PasswordPayload.Decode(r.Password);
        if (password is null) return BadRequest("Invalid password payload.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var business = new Business { LegalName = r.LegalName, RegistrationNo = r.RegistrationNo };
        db.Businesses.Add(business);
        await db.SaveChangesAsync(ct);
        db.Users.Add(new AppUser
        {
            Email = r.OwnerEmail,
            PasswordHash = PasswordHasher.Hash(password),
            Role = Roles.Owner,
            BusinessId = business.Id
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Accepted(new { businessId = business.Id, business.KybStatus });
    }

    /// <summary>Stands in for the KYB provider's result. Approval opens the account and card.</summary>
    [HttpPost("applications/{businessId:long}/decision"), Authorize(Roles = Roles.Reviewer)]
    public async Task<IActionResult> Decide(long businessId, KybDecision r, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var business = await db.Businesses.SingleOrDefaultAsync(b => b.Id == businessId, ct);
        if (business is null) return NotFound("Application not found");

        if (business.KybStatus == "APPROVED" && r.Approved)
        {
            var existingAccount = await db.Accounts.AsNoTracking()
                .SingleOrDefaultAsync(a => a.BusinessId == businessId, ct);
            if (existingAccount is not null)
            {
                await tx.CommitAsync(ct);
                return Ok(new { businessId, status = "APPROVED", accountId = (long?)existingAccount.Id });
            }

            var card = await issuer.IssueAsync(businessId, ct);
            var repairedAccountId = await ledger.OpenAccountAsync(businessId, card.Token, card.Last4, ct);
            await tx.CommitAsync(ct);
            return Ok(new { businessId, status = "APPROVED", accountId = (long?)repairedAccountId });
        }

        var status = r.Approved ? "APPROVED" : "REJECTED";
        var changed = await db.Businesses.Where(b => b.Id == businessId && b.KybStatus == "PENDING")
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.KybStatus, status), ct);
        if (changed == 0) return Conflict("Application not found or already decided");

        long? accountId = null;
        if (r.Approved)
        {
            var card = await issuer.IssueAsync(businessId, ct);
            accountId = await ledger.OpenAccountAsync(businessId, card.Token, card.Last4, ct);
        }
        db.AuditLogs.Add(new AuditLog
        {
            Actor = User.UserId().ToString(), Action = "KYB_" + status, SubjectRef = businessId.ToString(),
            Details = System.Text.Json.JsonSerializer.Serialize(new { r.Reason })
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(new { businessId, status, accountId });
    }
}
