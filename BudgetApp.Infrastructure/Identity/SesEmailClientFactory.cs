using Amazon;
using Amazon.SimpleEmailV2;

namespace BudgetApp.Infrastructure.Identity;

/// <summary>
/// Builds the SES v2 client with no explicit keys. The SDK default credential chain supplies
/// the ECS task role in AWS. Callers that already have a client, including tests, must not call this.
/// </summary>
public static class SesEmailClientFactory
{
    public static IAmazonSimpleEmailServiceV2 Create(string region)
    {
        var config = new AmazonSimpleEmailServiceV2Config
        {
            RegionEndpoint = RegionEndpoint.GetBySystemName(region)
        };
        return new AmazonSimpleEmailServiceV2Client(config);
    }
}
