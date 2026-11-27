namespace DigDoss;

public sealed class OperationsLog(string folder) : ILoggerProvider
{
    private readonly object gate = new();

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);
    public void Dispose() { }

    private sealed class FileLogger(OperationsLog owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level is >= LogLevel.Warning and < LogLevel.None &&
            category.StartsWith("DigDoss.", StringComparison.Ordinal);

        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> format)
        {
            if (!IsEnabled(level)) return;
            var now = BelgianTime.Local(DateTimeOffset.UtcNow);
            lock (owner.gate)
            {
                try
                {
                    Directory.CreateDirectory(owner.Folder);
                    File.AppendAllText(Path.Combine(owner.Folder, $"digdoss-{now:yyyy-MM-dd}.log"),
                        $"{now:O} {level} {category} {format(state, null)}{Environment.NewLine}");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Console.Error.WriteLine("Het lokale beheerlog kan niet worden geschreven.");
                }
            }
        }
    }

    private string Folder { get; } = folder;
}
