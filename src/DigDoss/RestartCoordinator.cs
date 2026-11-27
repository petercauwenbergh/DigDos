namespace DigDoss;

public sealed class RestartState
{
    private Action? rollback;
    public string? Error { get; private set; }
    public void Prepare(Action restore)
    {
        Error = null;
        rollback = restore;
    }
    public void Confirm() => Interlocked.Exchange(ref rollback, null);

    public bool TryRestore()
    {
        if (Interlocked.Exchange(ref rollback, null) is not { } restore) return false;
        try
        {
            restore();
            Error = "De app kon niet starten met de nieuwe instellingen. De vorige configuratie is hersteld.";
            Console.Error.WriteLine(Error);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ConfigurationEditException)
        {
            Console.Error.WriteLine("Configuratieherstel is mislukt. Controleer het bestand op de server.");
            return false;
        }
    }
}

public sealed class RestartCoordinator(IHostApplicationLifetime lifetime, RestartState state)
{
    private readonly object gate = new();
    private volatile bool requested;
    public bool Requested => requested;

    public void Apply(Func<Action> save, HttpResponse response)
    {
        lock (gate)
        {
            if (Requested) throw new ConfigurationEditException("Er wordt al een configuratie toegepast.");
            state.Prepare(save());
            requested = true;
        }
        response.OnCompleted(() =>
        {
            _ = Task.Run(lifetime.StopApplication);
            return Task.CompletedTask;
        });
    }
}

public sealed class WindowsAppSupervisor(Func<CancellationToken, Task<int>> run, IHostApplicationLifetime lifetime) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { Environment.ExitCode = await run(stoppingToken); }
        finally { lifetime.StopApplication(); }
    }
}
