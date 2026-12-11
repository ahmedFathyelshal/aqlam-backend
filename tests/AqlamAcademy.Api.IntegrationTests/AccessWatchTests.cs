using System.Net;
using System.Net.Http.Json;
using AqlamAcademy.Infrastructure.Persistence;
using AqlamAcademy.Infrastructure.Persistence.Videos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AqlamAcademy.Api.IntegrationTests;

/// <summary>Account sharing and lesson copying leave a trace in the audit trail; nothing is blocked automatically.</summary>
[Collection(ApiCollection.Name)]
public class AccessWatchTests(ApiFactory factory)
{
    private async Task<List<string>> AuditAsync(Guid userId)
    {
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.AuditEntries.Where(a => a.TargetUserId == userId).OrderBy(a => a.AtUtc).Select(a => a.Action).ToListAsync();
    }

    [Fact]
    public async Task Signing_in_on_too_many_devices_ends_the_oldest_session_and_is_recorded()
    {
        var first = factory.CreateBrowserClient();
        var body = await TestUsers.RegisterAndLoginAsync(first, TestUsers.Student, "share");
        var userId = body.GetProperty("data").GetProperty("id").GetGuid();
        var userName = body.GetProperty("data").GetProperty("userName").GetString()!;

        // Each browser has its own device cookie. Limit is two, so the 3rd, 4th and 5th sign-ins each end one session.
        for (var i = 0; i < 4; i++)
            (await factory.CreateBrowserClient().PostAsJsonAsync("/api/Auth/login", new { userName, password = TestUsers.Password })).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.Unauthorized, (await first.PostAsync("/api/Auth/refresh", null)).StatusCode);

        var trail = await AuditAsync(userId);
        Assert.Equal(3, trail.Count(a => a == "session.evicted"));
        Assert.Single(trail, a => a == "session.shared-account");
    }

    [Fact]
    public async Task Video_opened_from_many_addresses_or_many_videos_or_replayed_is_recorded_once_each()
    {
        var client = factory.CreateBrowserClient();
        var body = await TestUsers.RegisterAndLoginAsync(client, TestUsers.Student, "watch");
        var userId = body.GetProperty("data").GetProperty("id").GetGuid();
        var watch = factory.Services.GetRequiredService<MediaWatch>();
        var org = Guid.NewGuid();
        string Prefix(int n) => $"hls/{org:N}/{Guid.NewGuid():N}/";

        // The same video from the same place again and again is normal.
        for (var i = 0; i < 20; i++)
            await watch.OpenedAsync(userId, "hls/x/y/", "10.0.0.1", default);
        Assert.Empty(await AuditAsync(userId));

        for (var i = 0; i < 6; i++)
            await watch.OpenedAsync(userId, "hls/x/y/", $"10.0.1.{i}", default);
        Assert.Single(await AuditAsync(userId), a => a == "media.shared-account");

        for (var i = 0; i < 20; i++)
            await watch.OpenedAsync(userId, Prefix(i), "10.0.0.1", default);
        await watch.KeyReplayAsync(userId, Prefix(0), "10.0.0.1", default);
        await watch.KeyReplayAsync(userId, Prefix(0), "10.0.0.1", default);

        var trail = await AuditAsync(userId);
        Assert.Single(trail, a => a == "media.shared-account");
        Assert.Single(trail, a => a == "media.bulk-access");
        Assert.Single(trail, a => a == "media.key-replay");
    }
}
