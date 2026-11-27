using System.Net;
using System.Net.Mail;

namespace DigDoss;

public sealed record ServiceStatus(bool? Share, bool? Odoo, DateTimeOffset? CheckedAt);

public sealed class MonitorService(DossierStore store, ICatalogSource source, PhotoUploads uploads, Settings settings,
    ILogger<MonitorService> log) : BackgroundService
{
    private volatile ServiceStatus state = new(null, null, null);
    public ServiceStatus State => state;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(settings.ProbeSeconds));
        Task<bool>? shareCheck = null;
        Task? recovery = null;
        do
        {
            if (shareCheck is null || shareCheck.IsCompleted)
                shareCheck = Task.Run(() =>
                {
                    try { store.Probe(); return true; }
                    catch (ShareException) { return false; }
                }, stoppingToken);

            var odooCheck = CheckOdoo(stoppingToken);
            bool share;
            try { share = await shareCheck.WaitAsync(TimeSpan.FromSeconds(4), stoppingToken); }
            catch (TimeoutException) { share = false; }
            state = new(share, await odooCheck, DateTimeOffset.UtcNow);
            if (share && (recovery is null || recovery.IsCompleted))
                recovery = Task.Run(() => Recover(stoppingToken), stoppingToken);
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task Recover(CancellationToken ct)
    {
        try { await uploads.Recover(ct); }
        catch (Microsoft.Data.Sqlite.SqliteException) { log.LogError("Het lokale uploadjournaal is onbereikbaar."); }
    }

    private async Task<bool> CheckOdoo(CancellationToken ct)
    {
        try { await source.Probe(ct); return true; }
        catch (UpstreamException) { return false; }
    }
}

public sealed class RefreshService(Catalog catalog, Settings settings) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var scheduled = BelgianTime.Next(DateTimeOffset.UtcNow, settings.RefreshAt);
        await catalog.Refresh(stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        var retry = DateTimeOffset.UtcNow.AddMinutes(1);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var now = DateTimeOffset.UtcNow;
            if (now < scheduled && !(catalog.State.LastSuccess is null && now >= retry)) continue;
            if (now >= scheduled) scheduled = BelgianTime.Next(now, settings.RefreshAt);
            await catalog.Refresh(stoppingToken);
            retry = DateTimeOffset.UtcNow.AddMinutes(1);
        }
    }
}

public sealed class WeekMail(Audit audit, Settings settings, IConfiguration configuration, ILogger<WeekMail> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.Mail.Enabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        do
        {
            try { await SendPrevious(DateTimeOffset.UtcNow, stoppingToken); }
            catch (Exception ex) when (ex is SmtpException or IOException or Microsoft.Data.Sqlite.SqliteException or FormatException or InvalidOperationException)
            {
                log.LogWarning("Weekrapport kon niet worden verzonden of geregistreerd. Type {ErrorType}.", ex.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task SendPrevious(DateTimeOffset now, CancellationToken ct)
    {
        var local = BelgianTime.Local(now);
        var mail = settings.Mail;
        if (local.DayOfWeek == DayOfWeek.Monday && TimeOnly.FromDateTime(local.DateTime) < mail.SendAt) return;
        var week = BelgianTime.PreviousWeek(now);
        if (audit.Sent(week)) return;
        var rows = audit.Week(week);
        var success = rows.Count(r => r.Result == "Geslaagd");
        var articles = rows.Where(r => r.Article.Length > 0).Select(r => r.Article).Distinct().Count();
        var errors = rows.Where(r => r.Result != "Geslaagd").GroupBy(r => r.Reason)
            .Select(group => $"{group.Count()} × {group.Key}");
        using var message = new MailMessage(mail.From, mail.To)
        {
            Subject = $"Digitaal Dossier | {week}",
            Body = $"Geslaagde uploads: {success}\nMislukt of geweigerd: {rows.Count - success}\nUnieke artikelen: {articles}\n\n" +
                string.Join("\n", errors)
        };
        using var client = new SmtpClient(mail.Host, mail.Port) { EnableSsl = mail.StartTls };
        if (mail.User.Length > 0)
        {
            var password = configuration[mail.PasswordReference] ?? throw new InvalidOperationException("SMTP-geheim ontbreekt.");
            client.Credentials = new NetworkCredential(mail.User, password);
        }
        await client.SendMailAsync(message, ct);
        audit.MarkSent(week);
    }
}
