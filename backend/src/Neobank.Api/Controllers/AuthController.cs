using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;

namespace Neobank.Api.Controllers;

/// <summary>Authentication and development signing endpoints.</summary>
[ApiController, Route("api/auth"), AllowAnonymous]
public class AuthController(IConfiguration config, NeobankDbContext db,
    SignatureVerifier signer, IHttpClientFactory httpClientFactory) : ControllerBase
{
    public record TokenRequest(string Email, string Password);
    public record OtpRequest(string Email, string Password);
    public record OtpVerifyRequest(string Email, string Code);

    [HttpPost("otp/request")]
    public async Task<IActionResult> RequestOtp(OtpRequest request, CancellationToken ct)
    {
        var password = PasswordPayload.Decode(request.Password);
        if (password is null) return BadRequest("Invalid password payload.");
        var user = await db.Users.SingleOrDefaultAsync(u => u.Email == request.Email, ct);
        if (user is null) return NotFound();
        if (!PasswordHasher.Verify(password, user.PasswordHash)) return Unauthorized();

        var otpEnabled = config.GetValue("Authentication:OtpEnabled", true);
        var skipOtpForLocalEmails = config.GetValue("Authentication:SkipOtpForLocalEmails", false);
        var isLocalEmail = request.Email.Contains(".local", StringComparison.OrdinalIgnoreCase);


        // Console.WriteLine($"OTP Enabled: {otpEnabled}, Skip OTP for Local Emails: {skipOtpForLocalEmails}, Is Local Email: {isLocalEmail}");
        // Console.WriteLine(skipOtpForLocalEmails && isLocalEmail ? "Skipping OTP for local email." : "OTP required.");

        if (!otpEnabled || (skipOtpForLocalEmails && isLocalEmail))
            return Ok(new { sent = false, otpRequired = false });

        var apiKey = config["Resend:ApiKey"];
        var from = config["Resend:From"];
        if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(from))
            return Problem("Resend OTP email is not configured.", statusCode: 503);

        var code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString("D6");
        await db.LoginOtps.Where(x => x.Email == request.Email && x.ConsumedAt == null)
            .ExecuteDeleteAsync(ct);
        db.LoginOtps.Add(new LoginOtp
        {
            Email = request.Email,
            CodeHash = Hash(code),
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10)
        });
        await db.SaveChangesAsync(ct);

        var client = httpClientFactory.CreateClient();
        using var resendRequest = new HttpRequestMessage(HttpMethod.Post, "https://api.resend.com/emails");
        resendRequest.Headers.Add("Authorization", $"Bearer {apiKey}");
        resendRequest.Content = JsonContent.Create(new
        {
            from,
            to = new[] { request.Email },
            subject = "Your Neobank sign-in code",
            html = $"<p>Your Neobank sign-in code is <strong>{code}</strong>. It expires in 10 minutes.</p>"
        });
        var resendResponse = await client.SendAsync(resendRequest, ct);
        if (!resendResponse.IsSuccessStatusCode)
            return StatusCode(502, "Unable to send OTP email.");

        return Ok(new { sent = true, otpRequired = true });
    }

    [HttpPost("otp/verify")]
    public async Task<IActionResult> VerifyOtp(OtpVerifyRequest request, CancellationToken ct)
    {
        var otp = await db.LoginOtps.Where(x => x.Email == request.Email && x.ConsumedAt == null)
            .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Email == request.Email, ct);
        if (otp is null || user is null) return Unauthorized();
        if (otp.ExpiresAt <= DateTimeOffset.UtcNow || otp.Attempts >= 5) return Unauthorized();
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(Hash(request.Code)),
                Encoding.UTF8.GetBytes(otp.CodeHash)))
        {
            otp.Attempts++;
            await db.SaveChangesAsync(ct);
            return Unauthorized();
        }

        otp.ConsumedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok(new { token = CreateToken(user) });
    }

    [HttpPost("token")]
    public async Task<IActionResult> Token(TokenRequest request)
    {
        var password = PasswordPayload.Decode(request.Password);
        if (password is null) return BadRequest("Invalid password payload.");
        var user = await db.Users.SingleOrDefaultAsync(u => u.Email == request.Email);
        if (user is null) return NotFound();
        if (!PasswordHasher.Verify(password, user.PasswordHash)) return Unauthorized();

        return Ok(new { token = CreateToken(user) });
    }

    private string CreateToken(AppUser user)
    {
        var userName = user.Email.Contains('@') ? user.Email.Split('@')[0] : user.Email;
        var claims = new List<Claim>
        {
            new("sub", user.Id.ToString()),
            new("role", user.Role),
            new("email", user.Email),
            new("name", userName)
        };
        if (user.BusinessId is { } businessId) claims.Add(new("business_id", businessId.ToString()));
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(config["Jwt:Key"]!));
        var token = new JwtSecurityToken("neobank", "neobank", claims, expires: DateTime.UtcNow.AddHours(8),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static string Hash(string value)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(bytes);
    }

    [HttpPost("sign/{provider}")]
    public async Task<IActionResult> Sign(string provider)
    {
        using var reader = new StreamReader(Request.Body);
        var signature = signer.Sign(provider, await reader.ReadToEndAsync());
        return signature is null ? NotFound() : Ok(new { signature });
    }
}
