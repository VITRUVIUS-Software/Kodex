using Microsoft.EntityFrameworkCore;

namespace Kodex.Library;

/// <summary>Scans the library when the service starts and then every few minutes, unless a scan is already running.</summary>
public sealed class ScanLoop : BackgroundService
{
    private readonly IServiceScopeFactory scopes;
    private readonly ScanState state;
    private readonly IConfiguration configuration;
    private readonly ILogger<ScanLoop> logger;
    private readonly TimeProvider time;

    public ScanLoop(IServiceScopeFactory scopes, ScanState state, IConfiguration configuration, ILogger<ScanLoop> logger, TimeProvider time)
    {
        this.time = time;
        this.scopes = scopes;
        this.state = state;
        this.configuration = configuration;
        this.logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var minutes = await this.MinutesAsync(stoppingToken);
            if (minutes > 0 && this.state.TryStart())
            {
                await RunHeldAsync(this.scopes, this.state, this.logger, stoppingToken);
            }
            // The timer waits after its own scan, and a manual one does not reset it: clients cannot work this out themselves.
            this.state.NextAt = minutes > 0 ? this.time.GetUtcNow().AddMinutes(minutes) : null;
            // Off (0) is checked again each minute, so switching the timer on needs no restart.
            await Task.Delay(TimeSpan.FromMinutes(Math.Max(minutes, 1)), stoppingToken);
        }
    }

    // Read each round, so a changed interval applies without a restart. 0 switches the timer off.
    // Configuration wins over the settings row: the tests set 0 there, so no timed scan ever starts under them.
    private async Task<int> MinutesAsync(CancellationToken cancellationToken)
    {
        if (this.configuration.GetValue<int?>("Kodex:ScanMinutes") is { } configured)
        {
            return configured;
        }
        try
        {
            await using var scope = this.scopes.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<KodexDbContext>();
            return await database.Set<Settings>().AsNoTracking().Select(s => s.ScanMinutes).SingleAsync(cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // An exception here would stop the loop for good; the database may be back next minute.
            this.logger.LogError(e, "Scan interval could not be read");
            return 0;
        }
    }

    /// <summary>Runs the scan the caller holds (its <see cref="ScanState.TryStart"/> succeeded) and always releases it. The timer and the manual scan both go through here.</summary>
    internal static async Task RunHeldAsync(IServiceScopeFactory scopes, ScanState state, ILogger logger, CancellationToken cancellationToken)
    {
        var summary = new ScanSummary(0, 0, 0, 0, 0, "scan-stopped");
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            summary = await scope.ServiceProvider.GetRequiredService<LibraryScanner>().RunAsync(cancellationToken);
            if (summary.Error is not null)
            {
                // library-unavailable: the mount is not up; an operator has to see it.
                logger.LogWarning("Library scan refused: {Summary}", summary);
            }
            else
            {
                logger.LogInformation("Library scan: {Summary}", summary);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Logged, not thrown: the timer goes on, and the next scan may find the database or the library back.
            logger.LogError(e, "Library scan failed");
            summary = summary with { Error = "scan-failed" };
        }
        finally
        {
            // Always, or the state would say "running" forever and refuse every later scan.
            state.Finish(summary);
        }
    }
}
