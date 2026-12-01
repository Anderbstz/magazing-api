namespace Magazing.Application.DTOs.Users;

public class ClosedSessionDto
{
    public Guid SessionId { get; set; }

    public Guid UserId { get; set; }

    public string Username { get; set; } = null!;

    public string FullName { get; set; } = null!;

    public string? IpAddress { get; set; }

    public string? UserAgent { get; set; }

    public DateTime StartedAt { get; set; }

    public DateTime ClosedAt { get; set; }

    public string? Reason { get; set; }

    public Guid? ClosedById { get; set; }

    public string? ClosedByName { get; set; }
}
