using Magazing.Application.DTOs.Users;
using Magazing.Domain.Entities;
using Magazing.Domain.Repositories;
using Magazing.Domain.Services.Security;
using MediatR;

namespace Magazing.Application.UseCases.Users.Queries;

public record GetClosedSessionsQuery(int Days = 7) : IRequest<List<ClosedSessionDto>>;

internal sealed class GetClosedSessionsQueryHandler(IUnitOfWork unitOfWork)
    : IRequestHandler<GetClosedSessionsQuery, List<ClosedSessionDto>>
{
    private const int MaxDays = 30;
    private const int MaxRows = 100;

    public async Task<List<ClosedSessionDto>> Handle(GetClosedSessionsQuery request, CancellationToken cancellationToken)
    {
        var since = DateTime.UtcNow.AddDays(-Math.Clamp(request.Days, 1, MaxDays));

        var tokens = (await unitOfWork.Repository<RefreshToken>().FindAsync(
                item => item.RevokedAt != null
                    && item.RevokedAt >= since
                    && item.ReplacedByTokenHash == null
                    && item.RevokeReason != SessionRevocation.Rotated,
                cancellationToken))
            .OrderByDescending(item => item.RevokedAt)
            .Take(MaxRows)
            .ToList();

        var userIds = tokens.Select(item => item.UserId)
            .Concat(tokens.Where(item => item.RevokedBy != null).Select(item => item.RevokedBy!.Value))
            .Distinct()
            .ToList();

        var users = (await unitOfWork.Repository<User>().FindAsync(item => userIds.Contains(item.UserId), cancellationToken))
            .ToDictionary(item => item.UserId);

        return tokens
            .Where(item => users.ContainsKey(item.UserId))
            .Select(item => new ClosedSessionDto
            {
                SessionId = item.RefreshTokenId,
                UserId = item.UserId,
                Username = users[item.UserId].Username,
                FullName = users[item.UserId].FullName,
                IpAddress = item.CreatedByIp,
                UserAgent = item.UserAgent,
                StartedAt = item.SessionStartedAt ?? item.CreatedAt,
                ClosedAt = item.RevokedAt!.Value,
                Reason = item.RevokeReason,
                ClosedById = item.RevokedBy,
                ClosedByName = item.RevokedBy is { } by && users.TryGetValue(by, out var closer) ? closer.FullName : null
            })
            .ToList();
    }
}
