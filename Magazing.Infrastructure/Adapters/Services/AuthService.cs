using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Magazing.Application.DTOs.Auth;
using Magazing.Application.Services.Security;
using Magazing.Application.Services;
using Magazing.Domain.Entities;
using Magazing.Domain.Repositories;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;

namespace Magazing.Infrastructure.Adapters.Services;

public class AuthService(IUnitOfWork unitOfWork, IPasswordHasher passwordHasher, IGoogleTokenVerifier googleTokenVerifier, IConfiguration configuration) : IAuthService
{
    private const string InvalidCredentialsMessage = "Credenciales inválidas.";
    private const string InvalidRefreshTokenMessage = "El refresh token es inválido o expiró.";
    private const int MaxUserAgentLength = 300;
    private const string ExpiredTemporaryPasswordMessage = "Tu contraseña temporal venció. Pide al administrador que te reenvíe el acceso.";

    public async Task<AuthResponse> LoginAsync(string username, string password, string? ipAddress, string? userAgent, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
        {
            throw new UnauthorizedAccessException(InvalidCredentialsMessage);
        }

        var users = unitOfWork.Repository<User>();
        var user = await users.FirstOrDefaultAsync(item => item.Username == username.Trim(), cancellationToken);

        if (user is null || !passwordHasher.Verify(password, user.PasswordHash))
        {
            throw new UnauthorizedAccessException(InvalidCredentialsMessage);
        }

        if (!user.IsActive)
        {
            throw new UnauthorizedAccessException("El usuario está inactivo.");
        }

        if (HasExpiredTemporaryPassword(user))
        {
            throw new UnauthorizedAccessException(ExpiredTemporaryPasswordMessage);
        }

        user.LastLoginAt = DateTime.UtcNow;
        users.Update(user);

        return await IssueTokensAsync(user, GenerateRefreshToken(), new SessionInfo(ipAddress, userAgent, null), cancellationToken);
    }

    public async Task<AuthResponse> LoginWithGoogleAsync(string idToken, string? ipAddress, string? userAgent, CancellationToken cancellationToken = default)
    {
        var identity = await googleTokenVerifier.VerifyAsync(idToken, cancellationToken);

        var users = unitOfWork.Repository<User>();
        var user = await users.FirstOrDefaultAsync(item => item.Email.ToLower() == identity.Email, cancellationToken)
            ?? throw new UnauthorizedAccessException("Tu correo de Google no corresponde a ningún usuario de Magazing.");

        if (!user.IsActive)
        {
            throw new UnauthorizedAccessException("El usuario está inactivo.");
        }

        var (_, permissions) = await GetRolesAndPermissionsAsync(user.UserId, cancellationToken);
        if (!permissions.Contains(Permissions.UsersManage))
        {
            throw new UnauthorizedAccessException("El acceso con Google es solo para administradores. Entra con tu usuario y contraseña.");
        }

        if (HasExpiredTemporaryPassword(user))
        {
            throw new UnauthorizedAccessException(ExpiredTemporaryPasswordMessage);
        }

        user.LastLoginAt = DateTime.UtcNow;
        users.Update(user);

        return await IssueTokensAsync(user, GenerateRefreshToken(), new SessionInfo(ipAddress, userAgent, null), cancellationToken);
    }

    public async Task<AuthResponse> RefreshAsync(string refreshToken, string? ipAddress, string? userAgent, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            throw new UnauthorizedAccessException(InvalidRefreshTokenMessage);
        }

        var refreshTokens = unitOfWork.Repository<RefreshToken>();
        var tokenHash = HashToken(refreshToken);
        var storedToken = await refreshTokens.FirstOrDefaultAsync(item => item.TokenHash == tokenHash, cancellationToken);

        if (storedToken is null || storedToken.RevokedAt is not null || storedToken.ExpiresAt <= DateTime.UtcNow)
        {
            throw new UnauthorizedAccessException(InvalidRefreshTokenMessage);
        }

        var user = await unitOfWork.Repository<User>().FirstOrDefaultAsync(item => item.UserId == storedToken.UserId, cancellationToken);
        if (user is null || !user.IsActive)
        {
            throw new UnauthorizedAccessException(InvalidRefreshTokenMessage);
        }

        if (HasExpiredTemporaryPassword(user))
        {
            throw new UnauthorizedAccessException(ExpiredTemporaryPasswordMessage);
        }

        var newRefreshToken = GenerateRefreshToken();

        storedToken.RevokedAt = DateTime.UtcNow;
        storedToken.ReplacedByTokenHash = HashToken(newRefreshToken);
        refreshTokens.Update(storedToken);

        return await IssueTokensAsync(
            user,
            newRefreshToken,
            new SessionInfo(ipAddress, storedToken.UserAgent ?? userAgent, storedToken.SessionStartedAt ?? storedToken.CreatedAt),
            cancellationToken);
    }

    public async Task LogoutAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return;
        }

        var refreshTokens = unitOfWork.Repository<RefreshToken>();
        var tokenHash = HashToken(refreshToken);
        var storedToken = await refreshTokens.FirstOrDefaultAsync(item => item.TokenHash == tokenHash, cancellationToken);

        if (storedToken is null || storedToken.RevokedAt is not null)
        {
            return;
        }

        storedToken.RevokedAt = DateTime.UtcNow;
        refreshTokens.Update(storedToken);
        await unitOfWork.CompleteAsync(cancellationToken);
    }

    public async Task ChangePasswordAsync(Guid userId, string currentPassword, string newPassword, CancellationToken cancellationToken = default)
    {
        const int minPasswordLength = 8;

        var users = unitOfWork.Repository<User>();
        var user = await users.GetByIdAsync(userId, cancellationToken)
            ?? throw new UnauthorizedAccessException("El usuario no existe.");

        if (string.IsNullOrEmpty(currentPassword) || !passwordHasher.Verify(currentPassword, user.PasswordHash))
        {
            throw new InvalidOperationException("La contraseña actual no es correcta.");
        }

        if (string.IsNullOrEmpty(newPassword) || newPassword.Length < minPasswordLength)
        {
            throw new InvalidOperationException($"La nueva contraseña debe tener al menos {minPasswordLength} caracteres.");
        }

        if (passwordHasher.Verify(newPassword, user.PasswordHash))
        {
            throw new InvalidOperationException("La nueva contraseña debe ser distinta de la actual.");
        }

        var now = DateTime.UtcNow;
        user.PasswordHash = passwordHasher.Hash(newPassword);
        user.MustChangePassword = false;
        user.TempPasswordExpiresAt = null;
        user.UpdatedAt = now;

        var refreshTokens = unitOfWork.Repository<RefreshToken>();
        foreach (var token in await refreshTokens.FindAsync(item => item.UserId == userId && item.RevokedAt == null, cancellationToken))
        {
            token.RevokedAt = now;
            refreshTokens.Update(token);
        }

        await unitOfWork.CompleteAsync(cancellationToken);
    }

    private async Task<AuthResponse> IssueTokensAsync(User user, string refreshToken, SessionInfo session, CancellationToken cancellationToken)
    {
        var (roles, permissions) = await GetRolesAndPermissionsAsync(user.UserId, cancellationToken);

        var now = DateTime.UtcNow;
        var accessTokenExpiresAt = now.AddMinutes(GetIntSetting("Jwt:AccessTokenMinutes", 30));
        var refreshTokenExpiresAt = now.AddDays(GetIntSetting("Jwt:RefreshTokenDays", 7));

        var sessionId = Guid.NewGuid();
        await unitOfWork.Repository<RefreshToken>().AddAsync(new RefreshToken
        {
            RefreshTokenId = sessionId,
            UserId = user.UserId,
            TokenHash = HashToken(refreshToken),
            ExpiresAt = refreshTokenExpiresAt,
            CreatedAt = now,
            CreatedByIp = session.IpAddress,
            UserAgent = session.UserAgent is { Length: > MaxUserAgentLength } agent ? agent[..MaxUserAgentLength] : session.UserAgent,
            SessionStartedAt = session.StartedAt ?? now
        }, cancellationToken);

        await unitOfWork.CompleteAsync(cancellationToken);

        return new AuthResponse
        {
            AccessToken = CreateAccessToken(user, roles, permissions, sessionId, accessTokenExpiresAt),
            AccessTokenExpiresAt = accessTokenExpiresAt,
            RefreshToken = refreshToken,
            RefreshTokenExpiresAt = refreshTokenExpiresAt,
            UserId = user.UserId,
            Username = user.Username,
            Roles = roles,
            Permissions = permissions,
            MustChangePassword = user.MustChangePassword
        };
    }

    private async Task<(List<string> Roles, List<string> Permissions)> GetRolesAndPermissionsAsync(Guid userId, CancellationToken cancellationToken)
    {
        var roleIds = (await unitOfWork.Repository<UserRole>().FindAsync(item => item.UserId == userId, cancellationToken))
            .Select(item => item.RoleId)
            .ToList();

        var roles = (await unitOfWork.Repository<Role>().FindAsync(item => roleIds.Contains(item.RoleId), cancellationToken))
            .Select(item => item.Name)
            .OrderBy(name => name)
            .ToList();

        if (roles.Contains("ADMIN"))
        {
            var allPermissions = (await unitOfWork.Repository<Permission>().GetAllAsync(cancellationToken))
                .Select(item => item.Code)
                .OrderBy(code => code)
                .ToList();

            return (roles, allPermissions);
        }

        var permissionIds = (await unitOfWork.Repository<RolePermission>().FindAsync(item => roleIds.Contains(item.RoleId), cancellationToken))
            .Select(item => item.PermissionId)
            .Distinct()
            .ToList();

        var permissions = (await unitOfWork.Repository<Permission>().FindAsync(item => permissionIds.Contains(item.PermissionId), cancellationToken))
            .Select(item => item.Code)
            .OrderBy(code => code)
            .ToList();

        return (roles, permissions);
    }

    private string CreateAccessToken(User user, IEnumerable<string> roles, IEnumerable<string> permissions, Guid sessionId, DateTime expiresAt)
    {
        var secretKey = configuration["Jwt:SecretKey"];
        var issuer = configuration["Jwt:Issuer"];
        var audience = configuration["Jwt:Audience"];

        if (string.IsNullOrWhiteSpace(secretKey) || string.IsNullOrWhiteSpace(issuer) || string.IsNullOrWhiteSpace(audience))
        {
            throw new InvalidOperationException("La configuración de JWT está incompleta.");
        }

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.UserId.ToString()),
            new(JwtRegisteredClaimNames.UniqueName, user.Username),
            new(JwtRegisteredClaimNames.Email, user.Email),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new(JwtRegisteredClaimNames.Sid, sessionId.ToString())
        };

        if (user.MustChangePassword)
        {
            claims.Add(new Claim(TemporaryPassword.ClaimType, "true"));
        }

        claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));
        claims.AddRange(permissions.Select(permission => new Claim(Permissions.ClaimType, permission)));

        var signingKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secretKey));
        var credentials = new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: issuer,
            audience: audience,
            claims: claims,
            expires: expiresAt,
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static bool HasExpiredTemporaryPassword(User user)
    {
        return user.MustChangePassword && user.TempPasswordExpiresAt is { } expiresAt && expiresAt <= DateTime.UtcNow;
    }

    private int GetIntSetting(string key, int defaultValue)
    {
        return int.TryParse(configuration[key], out var value) && value > 0 ? value : defaultValue;
    }

    private static string GenerateRefreshToken()
    {
        return Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(64));
    }

    private static string HashToken(string token)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    private sealed record SessionInfo(string? IpAddress, string? UserAgent, DateTime? StartedAt);
}
