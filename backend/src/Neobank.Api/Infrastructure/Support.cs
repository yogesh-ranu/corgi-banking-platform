using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Diagnostics;
using Npgsql;

namespace Neobank.Api.Infrastructure;

public static class Roles
{
    public const string Owner = "OWNER";
    public const string Merchant = "MERCHANT";
    public const string Reviewer = "OPS_REVIEWER";
    public const string Approver = "OPS_APPROVER";
    public const string Ops = Reviewer + "," + Approver;
    public const string OpsMerchant = Ops + "," + Merchant;
    public const string OwnerMerchant = Owner + "," + Merchant;
}

public static class PasswordHasher
{
    private const int Iterations = 100000;

    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"$pbkdf2-sha256${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool Verify(string password, string encodedHash)
    {
        try
        {
            var parts = encodedHash.Split('$');
            if (parts.Length != 5 || parts[1] != "pbkdf2-sha256")
                return false;

            var iterations = int.Parse(parts[2]);
            var salt = Convert.FromBase64String(parts[3]);
            var expected = Convert.FromBase64String(parts[4]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch
        {
            return false;
        }
    }
}

public static class PasswordPayload
{
    // Base64 is obfuscation, not encryption or a substitute for HTTPS/TLS.
    public static string? Decode(string encodedPassword)
    {
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(encodedPassword));
        }
        catch
        {
            return null;
        }
    }
}

public static class UserClaims
{
    public static long UserId(this ClaimsPrincipal user) => long.Parse(user.FindFirstValue("sub")!);
    public static long? BusinessIdOrNull(this ClaimsPrincipal user) =>
        long.TryParse(user.FindFirstValue("business_id"), out var businessId) ? businessId : null;
    public static long BusinessId(this ClaimsPrincipal user) =>
        user.BusinessIdOrNull()
        ?? throw new InvalidOperationException("The authenticated user has no valid business_id claim.");
}

public class DbExceptionHandler(ILogger<DbExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext ctx, Exception ex, CancellationToken ct)
    {
        var pg = ex as PostgresException ?? ex.InnerException as PostgresException;
        var (status, title) = pg?.SqlState switch
        {
            "P0001" => (422, pg.MessageText),                 // raised by a database trigger
            "23505" => (409, "The record already exists"),
            "23503" or "23514" or "23502" => (422, "The request breaks a data rule"),
            _ when ex is BankRuleException => (422, ex.Message),
            _ when ex is NpgsqlException || ex.InnerException is NpgsqlException => (503, "Ledger unavailable"),
            _ => (500, "Unexpected error")
        };
        logger.LogError(ex, "Request failed with {Status}", status);
        ctx.Response.StatusCode = status;
        await ctx.Response.WriteAsJsonAsync(new ProblemDetails { Status = status, Title = title }, ct);
        return true;
    }
}

/// <summary>HMAC-SHA256 (hex) of the raw request body, one secret per provider.</summary>
public class SignatureVerifier(IConfiguration config)
{
    public string? Sign(string provider, string body)
    {
        var secret = config[$"Webhooks:Secrets:{provider}"];
        return secret is null ? null : Convert.ToHexString(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body)));
    }

    public async Task<string?> ReadVerifiedBodyAsync(HttpRequest request, string provider)
    {
        using var reader = new StreamReader(request.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync();
        var expected = Sign(provider, body);
        var actual = request.Headers["X-Signature"].ToString().ToUpperInvariant();
        return expected is not null && CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(actual)) ? body : null;
    }
}

// Stand-in for the card issuer. Only a token and last four digits are kept.
public interface ICardIssuer
{
    Task<(string Token, string Last4)> IssueAsync(long businessId, CancellationToken ct);
}

public class FakeCardIssuer : ICardIssuer
{
    public Task<(string Token, string Last4)> IssueAsync(long businessId, CancellationToken ct) =>
        Task.FromResult(($"tok_{Guid.NewGuid():N}", Random.Shared.Next(0, 10000).ToString("D4")));
}
