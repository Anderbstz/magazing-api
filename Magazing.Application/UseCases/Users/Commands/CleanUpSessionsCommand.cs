using Magazing.Domain.Entities;
using Magazing.Domain.Repositories;
using Magazing.Domain.Services.Security;
using MediatR;

namespace Magazing.Application.UseCases.Users.Commands;

public record CleanUpSessionsCommand(int IdleHours, int HistoryDays) : IRequest<SessionCleanupResult>;

public record SessionCleanupResult(int Closed, int Purged);

internal sealed class CleanUpSessionsCommandHandler(IUnitOfWork unitOfWork)
    : IRequestHandler<CleanUpSessionsCommand, SessionCleanupResult>
{
    public async Task<SessionCleanupResult> Handle(CleanUpSessionsCommand request, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var idleSince = now.AddHours(-Math.Max(request.IdleHours, 1));
        var historySince = now.AddDays(-Math.Max(request.HistoryDays, 1));
        var tokens = unitOfWork.Repository<RefreshToken>();

        var abandoned = (await tokens.FindAsync(
                item => item.RevokedAt == null && (item.ExpiresAt <= now || item.CreatedAt < idleSince),
                cancellationToken))
            .ToList();

        foreach (var token in abandoned)
        {
            SessionRevocation.Revoke(token, SessionRevocation.Cleanup, null, now);
            tokens.Update(token);
        }

        var rotated = (await tokens.FindAsync(
                item => item.ReplacedByTokenHash != null && item.RevokedAt != null && item.RevokedAt < historySince,
                cancellationToken))
            .ToList();

        foreach (var token in rotated)
        {
            tokens.Delete(token);
        }

        await unitOfWork.CompleteAsync(cancellationToken);
        return new SessionCleanupResult(abandoned.Count, rotated.Count);
    }
}
