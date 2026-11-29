namespace Magazing.Application.DTOs.Users;

public class UserDto
{
    public Guid UserId { get; set; }

    public string Username { get; set; } = null!;

    public string Email { get; set; } = null!;

    public string FullName { get; set; } = null!;

    public Guid? BranchId { get; set; }

    public bool IsActive { get; set; }

    public bool EmailConfirmed { get; set; }

    public bool MustChangePassword { get; set; }

    public bool IsOwner { get; set; }

    public DateTime? TempPasswordExpiresAt { get; set; }

    public DateTime? LastLoginAt { get; set; }

    public DateTime CreatedAt { get; set; }

    public List<string> Roles { get; set; } = [];
}
