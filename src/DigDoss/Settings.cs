namespace DigDoss;

public sealed class Settings
{
    public string Root { get; set; } = @"\\fileserver\digsoss";
    public string Data { get; set; } = "";
    public bool Configured { get; set; }
    public PhotoFileFormat PhotoFormat { get; set; }
    public int MaxBytes { get; set; } = 12 * 1024 * 1024;
    public int MaxWidth { get; set; } = 6000;
    public int MaxHeight { get; set; } = 6000;
    public int MaxPixels { get; set; } = 24_000_000;
    public TimeOnly RefreshAt { get; set; } = new(2, 0);
    public int ProbeSeconds { get; set; } = 30;
    public OdooSettings Odoo { get; set; } = new();
    public DirectorySettings Directory { get; set; } = new();
    public MailSettings Mail { get; set; } = new();

    public bool HasValidLimits() =>
        Enum.IsDefined(PhotoFormat) && MaxBytes is >= 1024 and <= 32 * 1024 * 1024 &&
        MaxWidth is >= 1 and <= 16000 && MaxHeight is >= 1 and <= 16000 &&
        MaxPixels is >= 1 and <= 40_000_000 && ProbeSeconds is >= 2 and <= 3600 &&
        Odoo.TimeoutSeconds is >= 1 and <= 60 && Directory.Port is >= 1 and <= 65535;
}

public sealed class OdooSettings
{
    public bool UseInDevelopment { get; set; }
    public string Url { get; set; } = "";
    public string Database { get; set; } = "";
    public string User { get; set; } = "";
    public string KeyReference { get; set; } = "Secrets:OdooKey";
    public int TimeoutSeconds { get; set; } = 8;
    public int[] CompanyIds { get; set; } = [];
    public bool IncludeShared { get; set; } = true;
    public bool IncludeArchived { get; set; }
    public int PhotoGroupId { get; set; }
    public Dictionary<string, int> Users { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool HasCatalogConnection(IConfiguration configuration) =>
        Uri.TryCreate(Url, UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps &&
        address.UserInfo.Length == 0 && address.Query.Length == 0 && address.Fragment.Length == 0 &&
        CompanyIds.Length > 0 && CompanyIds.All(id => id > 0) &&
        !string.IsNullOrWhiteSpace(Database) && !string.IsNullOrWhiteSpace(User) &&
        !string.IsNullOrWhiteSpace(KeyReference) && !string.IsNullOrWhiteSpace(configuration[KeyReference]);
}

public sealed class DirectorySettings
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 636;
    public string UpnSuffix { get; set; } = "";
    public string[] ReadUsers { get; set; } = [];
}

public sealed class MailSettings
{
    public bool Enabled { get; set; }
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public bool StartTls { get; set; } = true;
    public string User { get; set; } = "";
    public string PasswordReference { get; set; } = "Secrets:MailPassword";
    public TimeOnly SendAt { get; set; } = new(8, 0);
}

public sealed record Product(int Id, string Reference, string Barcode, string Name, int? CompanyId,
    IReadOnlyDictionary<string, string>? Names = null)
{
    public string NameFor(string language) =>
        Names is not null && Names.TryGetValue(language, out var translated) && !string.IsNullOrWhiteSpace(translated)
            ? translated : Name;
}
public enum PhotoRight { Allowed, Denied, Unavailable }

public enum PhotoFileFormat { Png, Jpeg }

public static class PhotoFileFormats
{
    public static string Extension(this PhotoFileFormat format) => format switch
    {
        PhotoFileFormat.Png => ".png",
        PhotoFileFormat.Jpeg => ".jpg",
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };
}

public static class Article
{
    public static string? Normalize(string value)
    {
        if (value.Length == 10 && value[4] == '-') value = value.Remove(4, 1);
        return value.Length == 9 && value.All(char.IsAsciiDigit) ? value : null;
    }

    public static bool IsCode(string? value) =>
        value is { Length: > 0 and <= 128 } && !value.Any(char.IsControl);

    public static string Group(string article) => article[..2] + "G";

    public static string WithHyphen(string article) => article.Insert(4, "-");
}

public static class BelgianTime
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Brussels");
    public static DateTimeOffset Local(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, Zone);
    private static string FormatWeek(DateTime date) =>
        $"{System.Globalization.ISOWeek.GetYear(date):0000}-W{System.Globalization.ISOWeek.GetWeekOfYear(date):00}";

    public static string Week(DateTimeOffset instant) => FormatWeek(Local(instant).Date);
    public static string PreviousWeek(DateTimeOffset instant) => FormatWeek(Local(instant).Date.AddDays(-7));

    public static DateTimeOffset Next(DateTimeOffset now, TimeOnly at)
    {
        var date = Local(now).Date;
        var today = Occurrence(date, at);
        return today > now ? today : Occurrence(date.AddDays(1), at);
    }

    private static DateTimeOffset Occurrence(DateTime date, TimeOnly at)
    {
        var scheduled = date + at.ToTimeSpan();
        while (Zone.IsInvalidTime(scheduled)) scheduled = scheduled.AddMinutes(1);
        return new DateTimeOffset(scheduled, Zone.IsAmbiguousTime(scheduled)
            ? Zone.GetAmbiguousTimeOffsets(scheduled).Max() : Zone.GetUtcOffset(scheduled));
    }
}
