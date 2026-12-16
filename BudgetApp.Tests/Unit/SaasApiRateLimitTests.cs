using System.Security.Cryptography;
using System.Text;
using BudgetApp.Web.Hosting;
using Microsoft.AspNetCore.Http;

namespace BudgetApp.Tests.Unit;

public class SaasApiRateLimitTests
{
    [Fact]
    public void Partition_HashesTheKey_AndDoesNotKeepTheSecret()
    {
        const string key = "bgt_test_fake_budget_saas";
        var header = new DefaultHttpContext();
        header.Request.Headers["X-Api-Key"] = key;
        var bearer = new DefaultHttpContext();
        bearer.Request.Headers.Authorization = "Bearer " + key;

        var fromHeader = SaasApiRateLimit.Partition(header);
        var fromBearer = SaasApiRateLimit.Partition(bearer);

        Assert.Equal(fromHeader, fromBearer);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))), fromHeader);
        Assert.DoesNotContain(key, fromHeader, StringComparison.Ordinal);
        Assert.DoesNotContain("bgt_", fromHeader, StringComparison.Ordinal);
    }

    [Fact]
    public void Partition_WithoutAKey_IsAnonymous()
    {
        Assert.Equal("anonymous", SaasApiRateLimit.Partition(new DefaultHttpContext()));
    }
}
