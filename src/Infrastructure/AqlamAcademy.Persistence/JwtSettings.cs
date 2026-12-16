namespace AqlamAcademy.Infrastructure.Persistence;

public class JwtSettings
{
    public const string SectionName = "JwtSettings";

    public string Issuer { get; set; } = string.Empty;
    public string Audience { get; set; } = string.Empty;
    public int AccessTokenExpirationMinutes { get; set; } = 15;
    public int RefreshTokenExpirationDays { get; set; } = 7;
    /// <summary>How many browsers or devices one account may be signed in on at once; a new sign-in beyond this ends the oldest session.</summary>
    public int MaxDevices { get; set; } = 2;
    /// <summary>The same limit for people who work in a school (owner, admin, coordinator, teacher, assistant, finance): they use a phone, a laptop and a classroom screen.</summary>
    public int MaxDevicesStaff { get; set; } = 5;
    /// <summary>This many evicted sessions within a day marks the account as probably shared.</summary>
    public int SharedAccountEvictionsPerDay { get; set; } = 3;

    public RsaSigningSettings Rsa { get; set; } = new();
}

public class RsaSigningSettings
{
    public string PrivateKeyXml { get; set; } = string.Empty;
    public string PublicKeyXml { get; set; } = string.Empty;
}
