using Magazing.Application.UseCases.Users.Commands;
using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Magazing.Infrastructure.Adapters.Security;

public class SessionCleanupService(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<SessionCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Sessions:CleanupEnabled", true))
        {
            logger.LogInformation("La limpieza automática de sesiones está deshabilitada.");
            return;
        }

        var interval = TimeSpan.FromHours(Math.Max(configuration.GetValue("Sessions:CleanupIntervalHours", 6), 1));
        var idleHours = configuration.GetValue("Sessions:AbandonedAfterHours", 72);
        var historyDays = configuration.GetValue("Sessions:RotatedHistoryDays", 30);

        await Task.Delay(TimeSpan.FromMinutes(Math.Max(configuration.GetValue("Sessions:StartupDelayMinutes", 3), 0)), stoppingToken);

        using var timer = new PeriodicTimer(interval);

        do
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var result = await scope.ServiceProvider.GetRequiredService<ISender>()
                    .Send(new CleanUpSessionsCommand(idleHours, historyDays), stoppingToken);
                logger.LogInformation("Limpieza de sesiones: {Closed} cerradas, {Purged} renovaciones antiguas borradas.", result.Closed, result.Purged);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Error en la limpieza automática de sesiones.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
