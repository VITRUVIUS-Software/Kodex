namespace Kodex.Library;

/// <summary>Scans the library when the service starts and then every few minutes, unless a scan is already running.</summary>
public sealed class ScanLoop : BackgroundService
{
    private readonly IServiceScopeFactory scopes;
    private readonly ScanState state;
    private readonly IConfiguration configuration;
    private readonly ILogger<ScanLoop> logger;

    public ScanLoop(IServiceScopeFactory scopes, ScanState state, IConfiguration configuration, ILogger<ScanLoop> logger)
    {
        this.scopes = scopes;
        this.state = state;
        this.configuration = configuration;
        this.logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var minutes = this.Minutes();
            if (minutes > 0 && this.state.TryStart())
            {
                await this.ScanAsync(stoppingToken);
            }
            // Off (0) is checked again each minute, so switching the timer on needs no restart.
            await Task.Delay(TimeSpan.FromMinutes(Math.Max(minutes, 1)), stoppingToken);
        }
    }

    // Read each round, so a changed interval applies without a restart. 0 switches the timer off (the tests do).
    private int Minutes() => this.configuration.GetValue("Kodex:ScanMinutes", 10);

    private async Task ScanAsync(CancellationToken cancellationToken)
    {
        var summary = new ScanSummary(0, 0, 0, 0, 0, "scan-stopped");
        try
        {
            await using var scope = this.scopes.CreateAsyncScope();
            summary = await scope.ServiceProvider.GetRequiredService<LibraryScanner>().RunAsync(cancellationToken);
            if (summary.Error is not null)
            {
                // library-unavailable: the mount is not up; an operator has to see it.
                this.logger.LogWarning("Library scan refused: {Summary}", summary);
            }
            else
            {
                this.logger.LogInformation("Library scan: {Summary}", summary);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The timer goes on: the next round may find the database or the library back.
            this.logger.LogError(e, "Library scan failed");
            summary = summary with { Error = "scan-failed" };
        }
        finally
        {
            // Always, or the state would say "running" forever and refuse every later scan.
            this.state.Finish(summary);
        }
    }
}
