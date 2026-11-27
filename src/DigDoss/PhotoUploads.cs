using System.Security.Cryptography;

namespace DigDoss;

public sealed record UploadResult(int Status, string Message, string? File = null);

public sealed class PhotoUploads(DossierStore store, IPhotoProcessor processor, IPhotoRights rights, Audit audit, ILogger<PhotoUploads> log, Settings settings)
{
    private readonly SemaphoreSlim[] writers = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1)).ToArray();
    private readonly SemaphoreSlim processing = new(2);
    private SemaphoreSlim Writer(string article) => writers[(int)((uint)StringComparer.Ordinal.GetHashCode(article) % writers.Length)];

    public UploadResult Reject(Guid id, string user, string article, int status, string reason)
    {
        audit.Record(id, user, article, status == 403 ? "Geweigerd" : "Mislukt", reason);
        return new(status, reason);
    }

    public async Task<UploadResult> Upload(Guid id, string user, Product product, IFormFile photo, CancellationToken ct)
    {
        var article = Article.Normalize(product.Reference);
        if (article is null) return Reject(id, user, "", 400, "Ongeldig intern artikelnummer.");

        var grant = await rights.Check(user, product, ct);
        if (grant == PhotoRight.Unavailable)
        {
            const string reason = "Fotorecht kan tijdelijk niet worden gecontroleerd.";
            audit.Record(id, user, article, "Geweigerd", reason);
            return new(503, reason);
        }
        if (grant != PhotoRight.Allowed) return Reject(id, user, article, 403, "Je hebt geen fotorecht voor dit artikel.");

        var writer = Writer(article);
        await writer.WaitAsync(ct);
        var slot = false;
        try
        {
            var existing = audit.Get(id);
            if (existing is not null && (existing.User != user || existing.Article != article))
                return Reject(id, user, article, 409, "Deze upload-ID is al in gebruik.");
            if (existing?.State == "saved") return Saved(existing);
            if (existing?.State == "conflict") return new(409, "Bestandsconflict. Neem contact op met beheer.");
            if (audit.Pending(article) is { } pending)
            {
                Resume(pending);
                existing = audit.Get(id);
                if (existing?.State == "saved") return Saved(existing);
                if (existing?.State == "conflict") return new(409, "Bestandsconflict. Neem contact op met beheer.");
            }

            await processing.WaitAsync(ct);
            slot = true;
            using var encoded = await processor.Encode(photo, ct);
            ct.ThrowIfCancellationRequested();
            // Check again just before dossier writes, including after waiting for the article lock.
            grant = await rights.Check(user, product, ct);
            if (grant == PhotoRight.Unavailable)
            {
                const string reason = "Fotorecht kan tijdelijk niet worden gecontroleerd.";
                audit.Record(id, user, article, "Geweigerd", reason);
                return new(503, reason);
            }
            if (grant != PhotoRight.Allowed) return Reject(id, user, article, 403, "Je hebt geen fotorecht voor dit artikel.");
            if (existing?.State == "rolledback") audit.ResetRolledBack(existing, user, article);

            using var lease = store.OpenDirectory(article);
            var format = settings.PhotoFormat;
            var extension = format.Extension();
            var oldHash = lease is null ? null : DossierStore.Fingerprint(Path.Combine(lease.Path, article + extension));
            string? archive = null;
            if (oldHash is not null && lease is not null)
            {
                for (var sequence = 1; ; sequence++)
                {
                    archive = $"{article}_{sequence}{extension}";
                    try { File.GetAttributes(Path.Combine(lease.Path, archive)); }
                    catch (FileNotFoundException) { break; }
                }
            }

            var hash = Convert.ToHexString(SHA256.HashData(encoded));
            encoded.Position = 0;
            var plan = new UploadPlan(id, user, article, hash, oldHash, archive, "pending", format);
            if (!audit.Start(plan)) return Reject(id, user, article, 409, "Deze upload-ID is al in gebruik.");
            try
            {
                using var created = lease is null ? store.OpenDirectory(article, create: true) : null;
                var destination = lease?.Path ?? created!.Path;
                using var staged = new FileStream(DossierStore.Temp(destination, id), FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 65536, FileOptions.WriteThrough);
                encoded.CopyTo(staged);
                staged.Flush(flushToDisk: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.LogWarning("Tijdelijke foto schrijven mislukt voor upload {UploadId}.", id);
            }

            return Resume(plan);
        }
        catch (PhotoException ex) { return Reject(id, user, article, 400, ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.LogWarning("Dossieropslag onbereikbaar tijdens upload {UploadId}.", id);
            return Reject(id, user, article, 503, "Dossieropslag tijdelijk onbereikbaar. Probeer opnieuw.");
        }
        finally
        {
            if (slot) processing.Release();
            writer.Release();
        }
    }

    private static UploadResult Saved(UploadPlan plan) => new(200, "Opgeslagen", plan.Name);

    private UploadResult Resume(UploadPlan plan)
    {
        using var lease = store.OpenDirectory(plan.Article);
        if (lease is null)
        {
            if (plan.OldHash is not null) throw new ShareException();
            const string reason = "De dossiermap kon niet worden voorbereid. Probeer opnieuw.";
            audit.Finish(plan, "rolledback", reason);
            return new(503, reason);
        }
        var folder = lease.Path;
        var target = Path.Combine(folder, plan.Name);
        var temp = DossierStore.Temp(folder, plan.Id);
        var archive = plan.Archive is null ? null : Path.Combine(folder, plan.Archive);
        var stagedHash = DossierStore.Fingerprint(temp);
        var currentHash = DossierStore.Fingerprint(target);
        var archiveHash = archive is null ? null : DossierStore.Fingerprint(archive);

        if (stagedHash is null && currentHash == plan.NewHash && archiveHash == plan.OldHash)
        {
            audit.Finish(plan, "saved", "Foto gepubliceerd");
            return Saved(plan);
        }

        // A free archive slot plus the old bytes at the standard name means archiving has not started.
        if (stagedHash != plan.NewHash && currentHash == plan.OldHash && archiveHash is null)
            return RollBack(plan, "Foto kon niet volledig worden voorbereid", temp, stagedHash);

        try
        {
            if (archive is not null && plan.OldHash is not null && archiveHash is null && currentHash == plan.OldHash && stagedHash == plan.NewHash)
            {
                File.Move(target, archive);
                archiveHash = DossierStore.Fingerprint(archive);
                currentHash = DossierStore.Fingerprint(target);
            }
            if (currentHash is null && archiveHash == plan.OldHash && stagedHash == plan.NewHash)
            {
                File.Move(temp, target);
                if (DossierStore.Fingerprint(target) != plan.NewHash) return Conflict(plan);
                audit.Finish(plan, "saved", "Foto gepubliceerd");
                return Saved(plan);
            }
        }
        catch (IOException)
        {
            if (DossierStore.Fingerprint(temp) is null && DossierStore.Fingerprint(target) == plan.NewHash &&
                (archive is null || DossierStore.Fingerprint(archive) == plan.OldHash))
            {
                audit.Finish(plan, "saved", "Foto gepubliceerd");
                return Saved(plan);
            }
            if (archive is not null && DossierStore.Fingerprint(target) is null &&
                DossierStore.Fingerprint(archive) == plan.OldHash)
            {
                try { File.Move(archive, target); }
                catch (IOException) when (DossierStore.Fingerprint(target) is not null) { return Conflict(plan); }
                return RollBack(plan, "Publicatie mislukt. Vorige foto is hersteld", temp, stagedHash);
            }
            if (DossierStore.Fingerprint(target) == plan.OldHash &&
                (archive is null || DossierStore.Fingerprint(archive) is null))
                return RollBack(plan, "Publicatie mislukt. Probeer opnieuw", temp, stagedHash);
            return Conflict(plan);
        }

        if (archive is not null && currentHash is null && archiveHash == plan.OldHash)
        {
            try { File.Move(archive, target); }
            catch (IOException) when (DossierStore.Fingerprint(target) is not null) { return Conflict(plan); }
            return RollBack(plan, "Onderbroken upload. Vorige foto is hersteld", temp, stagedHash);
        }
        return Conflict(plan);
    }

    private UploadResult RollBack(UploadPlan plan, string reason, string temp, string? stagedHash)
    {
        if (stagedHash is not null && DossierStore.Fingerprint(temp) == stagedHash) File.Delete(temp);
        audit.Finish(plan, "rolledback", reason);
        return new(503, reason);
    }

    private UploadResult Conflict(UploadPlan plan)
    {
        const string reason = "Bestandsconflict. Neem contact op met beheer.";
        audit.Finish(plan, "conflict", reason);
        log.LogError("Extern bestandsconflict bij upload {UploadId} voor artikel {Article}.", plan.Id, plan.Article);
        return new(409, reason);
    }

    public async Task Recover(CancellationToken ct)
    {
        foreach (var row in audit.Pending())
        {
            var writer = Writer(row.Article);
            await writer.WaitAsync(ct);
            try
            {
                if (audit.Get(row.Id) is { State: "pending" } plan) Resume(plan);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.LogWarning("Herstel van upload {UploadId} wacht op dossieropslag.", row.Id);
            }
            finally { writer.Release(); }
        }
    }
}
