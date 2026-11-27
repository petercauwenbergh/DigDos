using System.Security.Cryptography;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Win32.SafeHandles;

namespace DigDoss;

public sealed class ShareException : IOException;
public sealed record DossierFile(string Name, string Mime, string Kind);
public sealed record DossierListing(bool Exists, IReadOnlyList<DossierFile> Files);

public sealed class DossierStore(Settings settings)
{
    private readonly string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(settings.Root));
    private static readonly FileExtensionContentTypeProvider Mime = new();
    private const string JournalPrefix = ".digdoss-";

    // On Windows, holding these handles without FILE_SHARE_DELETE keeps validated directories in place.
    internal sealed class DossierDirectory : IDisposable
    {
        private readonly List<SafeFileHandle> handles = [];
        public string Path { get; set; } = "";

        public bool Check(string path, bool required)
        {
            SafeFileHandle? handle = null;
            try
            {
                FileAttributes attributes;
                if (OperatingSystem.IsWindows()) (handle, attributes) = WindowsFiles.Open(path, directory: true);
                else attributes = File.GetAttributes(path);
                if (attributes.HasFlag(FileAttributes.ReparsePoint) || !attributes.HasFlag(FileAttributes.Directory))
                    throw new ShareException();
                if (handle is not null) handles.Add(handle);
                return true;
            }
            catch (Exception ex) when (!required && ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
            catch { handle?.Dispose(); throw; }
        }

        public void Dispose()
        {
            for (var i = handles.Count - 1; i >= 0; i--) handles[i].Dispose();
        }
    }

    private void CheckRoot(DossierDirectory lease)
    {
        var ancestors = new Stack<string>();
        for (string? path = root; path is not null; path = Path.GetDirectoryName(path)) ancestors.Push(path);
        foreach (var ancestor in ancestors) lease.Check(ancestor, true);
        using var listing = Directory.EnumerateFileSystemEntries(root).GetEnumerator();
        listing.MoveNext();
    }

    public void Probe()
    {
        using var lease = new DossierDirectory();
        try { CheckRoot(lease); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new ShareException(); }
    }

    public string? DirectoryFor(string article, bool create = false)
    {
        using var lease = OpenDirectory(article, create);
        return lease?.Path;
    }

    internal DossierDirectory? OpenDirectory(string article, bool create = false)
    {
        if (Article.Normalize(article) != article) throw new ArgumentException("Ongeldig artikelnummer.", nameof(article));
        var lease = new DossierDirectory();
        try
        {
            CheckRoot(lease);
            var group = Path.Combine(root, Article.Group(article));
            if (CheckOrCreate(lease, group, create))
            {
                var normalized = Path.Combine(group, article);
                var formatted = Path.Combine(group, Article.WithHyphen(article));
                if (lease.Check(normalized, false)) lease.Path = normalized;
                else if (CheckOrCreate(lease, formatted, create)) lease.Path = formatted;

                if (lease.Path.Length > 0) return lease;
            }
            lease.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lease.Dispose();
            throw new ShareException();
        }
    }

    private static bool CheckOrCreate(DossierDirectory lease, string path, bool create)
    {
        if (lease.Check(path, false)) return true;
        if (!create) return false;
        Directory.CreateDirectory(path);
        return lease.Check(path, true);
    }

    public static bool IsPublicName(string name)
    {
        if (name.Length is < 1 or > 255 || name.StartsWith('.') || name.EndsWith('.') || name.EndsWith(' ') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('/') || name.Contains('\\') ||
            name.Contains(':') || name.Any(char.IsControl)) return false;
        var device = name.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
        return device is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") &&
            !(device.Length == 4 && (device.StartsWith("COM") || device.StartsWith("LPT")) && "123456789¹²³".Contains(device[3]));
    }

    public static DossierFile Describe(string name)
    {
        var ext = Path.GetExtension(name).ToLowerInvariant();
        var kind = ext switch { ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif" or ".bmp" or ".avif" => "image", ".pdf" => "pdf", _ => "download" };
        Mime.TryGetContentType(name, out var mime);
        return new(name, kind switch { "pdf" => "application/pdf", "image" => mime ?? "image/avif", _ => "application/octet-stream" }, kind);
    }

    public DossierListing List(string article)
    {
        using var lease = OpenDirectory(article);
        if (lease is null) return new(false, []);
        try
        {
            var files = new DirectoryInfo(lease.Path).EnumerateFiles()
                .Where(f => IsPublicName(f.Name) &&
                    (f.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System)) == 0)
                .Select(f => Describe(f.Name))
                .OrderBy(f => f.Name.Equals(article + settings.PhotoFormat.Extension(), StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            return new(true, files);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new ShareException(); }
    }

    public (FileStream Stream, DossierFile File)? Open(string article, string name)
    {
        if (!IsPublicName(name)) return null;
        using var lease = OpenDirectory(article);
        if (lease is null) return null;
        try
        {
            var path = Path.Combine(lease.Path, name);
            var stream = OpenRead(path, publicFile: true);
            return stream is null ? null : (stream, Describe(name));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new ShareException(); }
    }

    public static string Temp(string folder, Guid upload) => Path.Combine(folder, JournalPrefix + upload.ToString("N") + ".tmp");

    private static FileStream? OpenRead(string path, bool publicFile)
    {
        if (OperatingSystem.IsWindows()) return WindowsFiles.OpenPhotoOrDocument(path, publicFile);
        var attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) throw new ShareException();
        if (publicFile && (attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) return null;
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
    }

    public static string? Fingerprint(string path)
    {
        try
        {
            using var file = OpenRead(path, publicFile: false)!;
            return Convert.ToHexString(SHA256.HashData(file));
        }
        catch (FileNotFoundException) { return null; }
    }
}
