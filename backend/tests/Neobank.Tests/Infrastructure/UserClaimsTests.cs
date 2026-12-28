using System.Security.Claims;
using Neobank.Api.Infrastructure;

namespace Neobank.Tests.Infrastructure;

public class UserClaimsTests
{
    [Fact]
    public void UserIdAndBusinessId_ReadClaims()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim("sub", "123"),
            new Claim("business_id", "456")
        }));

        Assert.Equal(123, principal.UserId());
        Assert.Equal(456, principal.BusinessId());
    }

    [Fact]
    public void Roles_ExposeExpectedNames()
    {
        Assert.Equal("OWNER", Roles.Owner);
        Assert.Equal("MERCHANT", Roles.Merchant);
        Assert.Equal("OPS_REVIEWER", Roles.Reviewer);
        Assert.Equal("OPS_APPROVER", Roles.Approver);
        Assert.Equal("OPS_REVIEWER,OPS_APPROVER", Roles.Ops);
    }
}
