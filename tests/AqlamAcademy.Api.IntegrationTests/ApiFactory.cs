using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using AqlamAcademy.Domain.Communication;
using AqlamAcademy.Infrastructure.Persistence.Messaging;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using System.Collections.Concurrent;
using Testcontainers.PostgreSql;

namespace AqlamAcademy.Api.IntegrationTests;

/// <summary>
/// Boots the real API against a throwaway PostgreSQL container. Startup applies migrations and seeds lookups.
/// Settings are passed as environment variables because Program reads them eagerly while building services.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string PlatformAdminUserName = "platformadmin";
    public const string PlatformAdminPassword = "Admin!Passw0rd";

    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder()
        .WithImage("postgres:17-alpine")
        .Build();

    /// <summary>What the push sender was asked to deliver (endpoint to payload) and which endpoints it reports as gone.</summary>
    public RecordingPushGateway Pushes { get; } = new();

    /// <summary>Connection string of the shared database in the test container.</summary>
    public string SharedConnectionString => _db.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _db.StartAsync();

        using var rsa = RSA.Create(2048);

        Environment.SetEnvironmentVariable("DatabaseSettings__ConnectionString", _db.GetConnectionString());
        Environment.SetEnvironmentVariable("JwtSettings__Rsa__PrivateKeyXml", rsa.ToXmlString(includePrivateParameters: true));
        Environment.SetEnvironmentVariable("RateLimiting__AuthPermitsPerMinute", "1000");
        Environment.SetEnvironmentVariable("RateLimiting__PublicPermitsPerMinute", "100000");
        // Tests upload tiny fake videos: let them play the uploaded file when no encrypted stream exists (the real rule is tested with ffmpeg in HlsTests).
        Environment.SetEnvironmentVariable("Videos__RequireStreaming", "false");
        if (Environment.GetEnvironmentVariable("AQLAM_TEST_FFMPEG") is { Length: > 0 } ffmpeg)
            Environment.SetEnvironmentVariable("Videos__FfmpegPath", ffmpeg);
        Environment.SetEnvironmentVariable("Platform__BootstrapAdmin__UserName", PlatformAdminUserName);
        Environment.SetEnvironmentVariable("Platform__BootstrapAdmin__Password", PlatformAdminPassword);
        Environment.SetEnvironmentVariable("JwtSettings__Rsa__PublicKeyXml", rsa.ToXmlString(includePrivateParameters: false));
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Development: auth cookies are not marked Secure, so they work over the in-memory HTTP test server.
        builder.UseEnvironment("Development");
        // Never call real browser vendors from tests: record what would have been pushed.
        builder.ConfigureTestServices(services => services.AddScoped<IPushGateway>(_ => Pushes));
    }

    public HttpClient CreateBrowserClient() => CreateClient(new WebApplicationFactoryClientOptions
    {
        HandleCookies = true,
        AllowAutoRedirect = false
    });

    async Task IAsyncLifetime.DisposeAsync()
    {
        await _db.DisposeAsync();
        await base.DisposeAsync();
    }
}

[CollectionDefinition(Name)]
public class ApiCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "api";
}

public sealed class RecordingPushGateway : IPushGateway
{
    public ConcurrentDictionary<string, ConcurrentQueue<string>> Sent { get; } = new();

    public Task<bool> SendAsync(PushSubscription subscription, string payloadJson, CancellationToken cancellationToken)
    {
        Sent.GetOrAdd(subscription.Endpoint, _ => new()).Enqueue(payloadJson);
        // An endpoint containing "gone" behaves like a browser that unsubscribed.
        return Task.FromResult(!subscription.Endpoint.Contains("gone"));
    }
}
