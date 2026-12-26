using Neobank.Data;

namespace Neobank.Tests.Data;

public class EntityDefaultsTests
{
    [Fact]
    public void Business_DefaultsToPendingAndUtcCreationTime()
    {
        var before = DateTimeOffset.UtcNow;
        var business = new Business();
        var after = DateTimeOffset.UtcNow;

        Assert.Equal("PENDING", business.KybStatus);
        Assert.InRange(business.CreatedAt, before, after);
    }

    [Fact]
    public void Account_DefaultsToUsdAndOpen()
    {
        var account = new Account();

        Assert.Equal("USD", account.Currency);
        Assert.Equal("OPEN", account.Status);
    }

    [Fact]
    public void Card_DefaultsToActive()
    {
        Assert.Equal("ACTIVE", new Card().Status);
    }

    [Fact]
    public void AuditLog_DefaultsAtToUtcNow()
    {
        var before = DateTimeOffset.UtcNow;
        var auditLog = new AuditLog();

        Assert.InRange(auditLog.At, before, DateTimeOffset.UtcNow);
    }
}
