using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Monkeysphere.Web.Tests;

public sealed class ProxyRedirectTests
{
    [Theory]
    [InlineData(true, "public.example.test", "https")]
    [InlineData(false, "backend.example.test", "http")]
    public async Task LoginRedirectUsesForwardedHostOnlyFromTrustedProxy(
        bool trusted, string expectedHost, string expectedScheme)
    {
        await using ProxyFactory factory = new(trusted);
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("http://backend.example.test"),
        });
        using HttpRequestMessage request = new(HttpMethod.Get, "/");
        request.Headers.Add("X-Forwarded-For", "192.0.2.20");
        request.Headers.Add("X-Forwarded-Proto", "https");
        request.Headers.Add("X-Forwarded-Host", "public.example.test");
        using HttpResponseMessage response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(expectedHost, response.Headers.Location!.Host);
        Assert.Equal(expectedScheme, response.Headers.Location.Scheme);
        Assert.Equal("/login", response.Headers.Location.AbsolutePath);
    }

    private sealed class ProxyFactory(bool trusted) : MonkeysphereApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("MONKEYSPHERE_TRUSTED_PROXIES", "192.0.2.10");
            builder.ConfigureServices(services => services.AddSingleton<IStartupFilter>(
                new PeerAddressFilter(trusted ? "192.0.2.10" : "192.0.2.11")));
        }
    }

    private sealed class PeerAddressFilter(string address) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, continuation) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(address);
                return continuation(context);
            });
            next(app);
        };
    }
}
