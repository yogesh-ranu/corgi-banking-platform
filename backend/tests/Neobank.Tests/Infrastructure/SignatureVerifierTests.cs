using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Neobank.Api.Infrastructure;

namespace Neobank.Tests.Infrastructure;

public class SignatureVerifierTests
{
    [Fact]
    public void Sign_ReturnsUppercaseHmacSha256ForConfiguredSecret()
    {
        var verifier = CreateVerifier("test-secret");

        var signature = verifier.Sign("stripe", "payload");

        Assert.NotNull(signature);
        Assert.Equal(signature, signature!.ToUpperInvariant());
        Assert.Equal(64, signature.Length);
    }

    [Fact]
    public void Sign_ReturnsNullWhenProviderHasNoSecret()
    {
        var verifier = CreateVerifier("test-secret");

        Assert.Null(verifier.Sign("unknown", "payload"));
    }

    [Fact]
    public async Task ReadVerifiedBodyAsync_ReturnsBodyForValidSignature()
    {
        var verifier = CreateVerifier("test-secret");
        var body = "{\"id\":\"evt_123\"}";
        var signature = verifier.Sign("stripe", body);
        var request = new DefaultHttpContext().Request;
        request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        request.Headers["X-Signature"] = signature;

        var result = await verifier.ReadVerifiedBodyAsync(request, "stripe");

        Assert.Equal(body, result);
    }

    [Fact]
    public async Task ReadVerifiedBodyAsync_ReturnsNullForInvalidSignature()
    {
        var verifier = CreateVerifier("test-secret");
        var body = "payload";
        var request = new DefaultHttpContext().Request;
        request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        request.Headers["X-Signature"] = new string('0', 64);

        var result = await verifier.ReadVerifiedBodyAsync(request, "stripe");

        Assert.Null(result);
    }

    private static SignatureVerifier CreateVerifier(string secret) =>
        new(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Webhooks:Secrets:stripe"] = secret
            })
            .Build());
}
