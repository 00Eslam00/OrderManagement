using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using TestSupport;

namespace Gateway.IntegrationTests;

/// <summary>
/// The gateway in front of a service it can't connect to at all: a stopped container whose name no longer resolves,
/// or an address that drops packets. Found by the Identity chaos experiment on compose (ADR-0019): without a connect
/// timeout every sign-in waited 4-11 s on the failing lookup.
/// </summary>
public sealed class UnreachableServiceTests(UnreachableServiceTests.Gateway gateway) : IClassFixture<UnreachableServiceTests.Gateway>
{
    [Fact]
    public async Task A_service_the_gateway_cannot_connect_to_fails_fast_instead_of_holding_the_request()
    {
        using var client = gateway.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Instance.Customer(Guid.NewGuid()));
        var watch = Stopwatch.StartNew();

        var response = await client.GetAsync("/api/v1/payments/0193a6f0-0000-7000-8000-000000000001", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBeOneOf(HttpStatusCode.BadGateway, HttpStatusCode.GatewayTimeout);
        watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(5));
    }

    /// <summary>Payment points at TEST-NET-1 (RFC 5737), where connection attempts go unanswered.</summary>
    public sealed class Gateway : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ReverseProxy:Clusters:payment:Destinations:primary:Address", "http://192.0.2.1:8080/");
            builder.UseSetting("ReverseProxy:Clusters:payment:HealthCheck:Active:Interval", "01:00:00"); // only the request meets it
            foreach (var (key, value) in TestTokens.Instance.ServiceSettings)
            {
                builder.UseSetting(key, value);
            }
        }
    }
}
