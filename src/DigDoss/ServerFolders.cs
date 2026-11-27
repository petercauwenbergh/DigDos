namespace DigDoss;

public sealed record FolderEntry(string Name, string Path, bool IsDirectory);
public sealed record FolderListing(string Path, string? Parent, IReadOnlyList<FolderEntry> Items);

public sealed class ServerFolders(Settings settings, IHostEnvironment environment)
{
    public static bool Within(string? path, string root)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    public FolderListing Browse(string? folder, bool files)
    {
        var sandbox = Path.Combine(environment.ContentRootPath, ".local");
        var path = string.IsNullOrWhiteSpace(folder) ? settings.Root : Path.GetFullPath(folder);
        if (environment.IsDevelopment() && !Within(path, sandbox))
            throw new ConfigurationEditException("Kies in Development een map onder .local.");
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
            throw new ConfigurationEditException("Gebruik een gewoon Windows-pad of UNC-pad.");

        new DossierStore(new Settings { Root = path }).Probe();
        var parent = Directory.GetParent(path)?.FullName;
        if (environment.IsDevelopment() && !Within(parent, sandbox)) parent = null;
        var items = new DirectoryInfo(path).EnumerateFileSystemInfos()
            .Where(info => (info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System)) == 0 &&
                (files || info is DirectoryInfo))
            .Take(250)
            .OrderBy(info => info.Name, StringComparer.OrdinalIgnoreCase)
            .Select(info => new FolderEntry(info.Name, info.FullName, info is DirectoryInfo))
            .ToArray();
        return new(path, parent, items);
    }
}
