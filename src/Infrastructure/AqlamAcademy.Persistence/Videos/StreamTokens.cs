using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace AqlamAcademy.Infrastructure.Persistence.Videos;

/// <summary>What a stream token carries: where the playlist lives, the key that opens its segments, and who it was made for.</summary>
public sealed record StreamGrant(string Prefix, byte[] Key, Guid? ViewerId);

/// <summary>
/// Short-lived, encrypted tokens for encrypted (HLS) playback. The token is made only after the lesson's access checks, so
/// holding it is the proof of access: the playlist and key addresses accept nothing else. It expires with the lesson link.
/// </summary>
public sealed class StreamTokens(IDataProtectionProvider protection, IOptions<VideoOptions> options)
{
    private const string Purpose = "video-stream";

    public string Create(string prefix, byte[] key, Guid? viewerId) =>
        Uri.EscapeDataString(protection.CreateProtector(Purpose).ToTimeLimitedDataProtector()
            .Protect($"{prefix}|{Convert.ToBase64String(key)}|{viewerId:N}", TimeSpan.FromMinutes(options.Value.StreamMinutes)));

    public StreamGrant? Read(string token)
    {
        try
        {
            var parts = protection.CreateProtector(Purpose).ToTimeLimitedDataProtector().Unprotect(token).Split('|', 3);
            if (parts.Length != 3)
                return null;
            return new StreamGrant(parts[0], Convert.FromBase64String(parts[1]), Guid.TryParseExact(parts[2], "N", out var viewer) ? viewer : null);
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or FormatException)
        {
            return null;
        }
    }
}
