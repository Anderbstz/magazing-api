using Magazing.Domain.Entities;

namespace Magazing.Domain.Services.Security;

public static class SessionRevocation
{
    public const string Rotated = "ROTATED";
    public const string Logout = "LOGOUT";
    public const string Admin = "ADMIN";
    public const string Inactive = "INACTIVE";
    public const string Account = "ACCOUNT";
    public const string Password = "PASSWORD";
    public const string Cleanup = "CLEANUP";

    public static void Revoke(RefreshToken token, string reason, Guid? revokedBy, DateTime at)
    {
        token.RevokedAt = at;
        token.RevokeReason = reason;
        token.RevokedBy = revokedBy;
    }
}
