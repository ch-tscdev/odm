namespace Odm.SharedKernel.Configuration;

/// <summary>
/// Example values from .env.example ("please-change", "please-set-…"). They are public, so a secret that still has one
/// is no secret: ODM refuses to start with them where they would give access (signing key, administrator password).
/// </summary>
public static class Placeholders
{
    public const string Prefix = "please-";

    /// <summary>The administrator password .env.example contained up to server 0.18.</summary>
    public const string FormerAdminPassword = "please-change";

    public static bool IsPlaceholder(string? value) =>
        value is not null && value.Trim().StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);
}
