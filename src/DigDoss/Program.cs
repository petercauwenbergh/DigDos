using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;
using DigDoss;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Hosting.WindowsServices;

var windowsService = WindowsServiceHelpers.IsWindowsService() && !args.Contains("--check") && !args.Contains("--audit-week");
if (windowsService)
{
    var service = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
    service.Services.AddWindowsService(options => options.ServiceName = "DigDoss");
    service.Services.AddHostedService(sp => new WindowsAppSupervisor(
        ct => RunUntilStopped(args, ct), sp.GetRequiredService<IHostApplicationLifetime>()));
    using var host = service.Build();
    await host.RunAsync();
    return Environment.ExitCode;
}
return await RunUntilStopped(args, CancellationToken.None);

static async Task<int> RunUntilStopped(string[] arguments, CancellationToken ct)
{
    var restart = new RestartState();
    while (!ct.IsCancellationRequested)
    {
        try
        {
            var (code, again) = await RunApplication(arguments, restart, ct);
            if (!again && !(code != 0 && restart.TryRestore())) return code;
        }
        catch (Exception) when (!ct.IsCancellationRequested && restart.TryRestore()) { }
    }
    return 0;
}

static async Task<(int Code, bool Restart)> RunApplication(string[] args, RestartState restart, CancellationToken ct)
{
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions
    {
        Args = [.. args, "--hostBuilder:reloadConfigOnChange=false"],
        ContentRootPath = WindowsServiceHelpers.IsWindowsService() || args.Contains("--check") || args.Contains("--audit-week")
            ? AppContext.BaseDirectory : Directory.GetCurrentDirectory()
    });
    var local = builder.Environment.IsDevelopment();
    var acceptance = builder.Environment.IsEnvironment("Acceptance");
    var check = args.Contains("--check");
    var auditArgument = Array.IndexOf(args, "--audit-week");
    var programData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "DigDoss");
    var productionState = Path.Combine(programData, "state");
    if (auditArgument >= 0)
    {
        if (auditArgument + 1 >= args.Length || !System.Text.RegularExpressions.Regex.IsMatch(args[auditArgument + 1], @"\A[0-9]{4}-W(?:0[1-9]|[1-4][0-9]|5[0-3])\z"))
        {
            Console.Error.WriteLine("Gebruik --audit-week JJJJ-Www [pad.csv].");
            return (2, false);
        }
        var week = args[auditArgument + 1];
        if (!File.Exists(Path.Combine(productionState, "audit.db")))
        {
            Console.Error.WriteLine("Het productie-auditbestand is niet gevonden of is ontoegankelijk.");
            return (1, false);
        }
        var csv = Audit.Csv(new Audit(new Settings { Data = productionState }).Week(week));
        if (auditArgument + 2 < args.Length)
            File.WriteAllText(args[auditArgument + 2], csv, new System.Text.UTF8Encoding(false));
        else
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Console.Write(csv);
        }
        return (0, false);
    }
    var configFile = Path.Combine(builder.Environment.ContentRootPath, $"appsettings.{builder.Environment.EnvironmentName}.json");
    if (local)
    {
        configFile = Path.Combine(builder.Environment.ContentRootPath, ".local", "appsettings.local.json");
        builder.Configuration.AddJsonFile(configFile, optional: true, reloadOnChange: false)
            .AddEnvironmentVariables().AddCommandLine(args);
    }
    else if (!acceptance)
    {
        configFile = Path.Combine(programData, "appsettings.local.json");
        builder.Configuration.AddJsonFile(configFile, optional: true);
    }
    if (!local)
    {
        // Read administration settings from bootstrap configuration before loading any editable file.
        if (acceptance) builder.Configuration.AddUserSecrets<Program>(optional: true);
        builder.Configuration.AddEnvironmentVariables();
    }
    if (!local && builder.Configuration["Administration:EditableFile"] is { Length: > 0 } editableFile)
    {
        configFile = Path.GetFullPath(editableFile, acceptance ? builder.Environment.ContentRootPath : programData);
        builder.Configuration.AddJsonFile(configFile, optional: true, reloadOnChange: false);
        if (acceptance) builder.Configuration.AddUserSecrets<Program>(optional: true);
        builder.Configuration.AddEnvironmentVariables();
    }

    IPNetwork? scannerSubnet = null;
    if (local && builder.Configuration["DevelopmentScannerSubnet"] is { Length: > 0 } subnet)
    {
        if (!IPNetwork.TryParse(subnet, out var parsedSubnet) || parsedSubnet.PrefixLength == 0 ||
            parsedSubnet.BaseAddress.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            throw new InvalidOperationException("Vul bij DevelopmentScannerSubnet een IPv4-subnet in CIDR-notatie in.");
        scannerSubnet = parsedSubnet;
    }

    var adminUsers = builder.Configuration.GetSection("Administration:Users").Get<string[]>() ?? [];
    var settings = builder.Configuration.GetSection("Dossier").Get<Settings>() ?? new();
    if (local)
    {
        var sandbox = Path.Combine(builder.Environment.ContentRootPath, ".local");
        var configuredRoot = builder.Configuration["Dossier:Root"];
        settings.Root = ServerFolders.Within(configuredRoot, sandbox)
            ? Path.GetFullPath(configuredRoot!) : Path.Combine(sandbox, "dossiers");
        settings.Data = Path.Combine(builder.Environment.ContentRootPath, ".local", "data");
        settings.Mail.Enabled = false;
        Directory.CreateDirectory(settings.Root);
    }
    else
    {
        if (!settings.Configured || !Path.IsPathFullyQualified(settings.Root) ||
            !settings.Odoo.HasCatalogConnection(builder.Configuration) ||
            string.IsNullOrWhiteSpace(settings.Directory.Host) || string.IsNullOrWhiteSpace(settings.Directory.UpnSuffix) ||
            settings.Odoo.PhotoGroupId <= 0 || settings.Odoo.Users.Any(pair => pair.Value <= 0) ||
            !check && !acceptance && string.IsNullOrWhiteSpace(builder.Configuration["Kestrel:Endpoints:Https:Url"]))
        {
            Console.Error.WriteLine("Vul eerst de serverconfiguratie en de verwijzingen naar geheimen in.");
            return (2, false);
        }
        settings.Odoo.Users = new(settings.Odoo.Users, StringComparer.OrdinalIgnoreCase);
        settings.Data = acceptance && settings.Data.Length > 0
            ? Path.GetFullPath(settings.Data, builder.Environment.ContentRootPath) : productionState;
    }

    if (!settings.HasValidLimits())
        throw new InvalidOperationException("Het ingestelde fotoformaat of de dossierlimieten zijn ongeldig.");

    builder.Services.AddSingleton(settings);
    builder.Services.AddSingleton<DossierStore>();
    builder.Services.AddSingleton<Audit>();
    builder.Services.AddSingleton<IPhotoProcessor, PhotoProcessor>();
    builder.Services.AddSingleton<PhotoUploads>();
    builder.Services.AddSingleton<Catalog>();
    builder.Services.AddHttpClient("Odoo", http => http.Timeout = TimeSpan.FromSeconds(settings.Odoo.TimeoutSeconds))
        .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
    if (!local || settings.Odoo.UseInDevelopment)
    {
        if (!settings.Odoo.HasCatalogConnection(builder.Configuration))
            throw new InvalidOperationException("Vul een HTTPS-adres, database, technische gebruiker, API-sleutel en bedrijfs-ID in voor Odoo.");
        builder.Services.AddSingleton(sp => new OdooClient(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("Odoo"), settings, builder.Configuration));
        builder.Services.AddSingleton<ICatalogSource>(sp => sp.GetRequiredService<OdooClient>());
    }
    else
    {
        builder.Services.AddSingleton<ICatalogSource>(sp => sp.GetRequiredService<DemoSource>());
    }

    if (local)
    {
        builder.Services.AddSingleton<DemoSource>();
        builder.Services.AddSingleton<IPhotoRights>(sp => new LocalPhotoRights(sp.GetRequiredService<LocalAccounts>(),
            sp.GetRequiredService<DemoSource>(), builder.Environment));
    }
    else
    {
        builder.Services.AddSingleton<IPhotoRights>(sp => new LocalPhotoRights(sp.GetRequiredService<LocalAccounts>(),
            sp.GetRequiredService<OdooClient>(), builder.Environment));
        builder.Services.AddSingleton<IIdentity, AdIdentity>();
    }

    if (check)
    {
        await using var checkHost = builder.Build();
        var services = checkHost.Services;
        var available = true;
        try { services.GetRequiredService<DossierStore>().Probe(); Console.WriteLine("Dossieropslag: bereikbaar"); }
        catch (ShareException) { Console.WriteLine("Dossieropslag: onbereikbaar of toegang geweigerd"); available = false; }
        try { await services.GetRequiredService<ICatalogSource>().Probe(CancellationToken.None); Console.WriteLine("Odoo-catalogus: bereikbaar"); }
        catch (UpstreamException) { Console.WriteLine("Odoo-catalogus: onbereikbaar of configuratie geweigerd"); available = false; }
        return (available ? 0 : 1, false);
    }

    Directory.CreateDirectory(settings.Data);
    using var instance = new FileStream(Path.Combine(settings.Data, "writer.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
    builder.Logging.AddProvider(new OperationsLog(Path.Combine(settings.Data, "logs")));
    builder.Services.AddSingleton<LocalAccounts>();
    builder.Services.AddSingleton<UserLanguages>();
    builder.Services.AddSingleton<RestartCoordinator>();
    builder.Services.AddSingleton(restart);
    builder.Services.AddSingleton<ServerFolders>();
    builder.Services.AddSingleton<MonitorService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<MonitorService>());
    builder.Services.AddHostedService<RefreshService>();
    builder.Services.AddHostedService<WeekMail>();
    builder.Services.AddSingleton(new ConfigurationEditor(configFile, local, builder.Configuration, settings));
    builder.Services.AddRazorPages(options =>
    {
        options.Conventions.AuthorizePage("/Index", "DossierBekijken");
        options.Conventions.AuthorizePage("/Admin", "ConfiguratieBeheren");
        options.Conventions.AuthorizePage("/Language");
    });
    var protection = builder.Services.AddDataProtection().SetApplicationName("DigDoss")
        .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(settings.Data, "keys")));
    if (OperatingSystem.IsWindows()) protection.ProtectKeysWithDpapi(protectToLocalMachine: true);
    builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
    {
        options.LoginPath = "/Login";
        options.Cookie.Name = "__Host-DigDoss";
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.SlidingExpiration = false;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.Events.OnValidatePrincipal = async context =>
        {
            var user = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
            if (user is not null && user.StartsWith(LocalAccounts.Prefix, StringComparison.Ordinal))
            {
                var account = context.HttpContext.RequestServices.GetRequiredService<LocalAccounts>()
                    .Find(user[LocalAccounts.Prefix.Length..]);
                if (account is { Enabled: true } && account.Stamp == context.Principal?.FindFirstValue(LocalAccounts.StampClaim))
                    return;
            }
            else if (!local) return;

            context.RejectPrincipal();
            await Microsoft.AspNetCore.Authentication.AuthenticationHttpContextExtensions.SignOutAsync(context.HttpContext);
        };
        options.Events.OnRedirectToAccessDenied = async context =>
        {
            context.Response.StatusCode = 403;
            await context.Response.WriteAsync(context.Request.Path.StartsWithSegments("/admin")
                ? UiText.T("Je hebt geen toegang tot configuratiebeheer.") : UiText.T("Je hebt geen toegang tot Digitaal Dossier."));
        };
        options.Events.OnRedirectToLogin = context =>
        {
            if (context.Request.Path.StartsWithSegments("/api")) context.Response.StatusCode = 401;
            else context.Response.Redirect(context.RedirectUri);
            return Task.CompletedTask;
        };
    });
    builder.Services.AddAuthorization(options =>
    {
        options.AddPolicy("ConfiguratieBeheren", policy => policy.RequireAuthenticatedUser().RequireAssertion(context =>
            context.User.FindFirstValue(ClaimTypes.NameIdentifier) is { } user &&
            (user.StartsWith(LocalAccounts.Prefix, StringComparison.Ordinal)
                ? context.User.IsInRole(nameof(AccountRole.Administrator))
                : !local && adminUsers.Contains(user, StringComparer.OrdinalIgnoreCase))));
        options.AddPolicy("DossierBekijken", policy => policy.RequireAuthenticatedUser().RequireAssertion(context =>
            local || context.User.FindFirstValue(ClaimTypes.NameIdentifier)?.StartsWith(LocalAccounts.Prefix, StringComparison.Ordinal) == true ||
            settings.Directory.ReadUsers.Length == 0 ||
            settings.Directory.ReadUsers.Contains(context.User.FindFirstValue(ClaimTypes.NameIdentifier),
                StringComparer.OrdinalIgnoreCase)));
    });
    builder.Services.AddAntiforgery(o => { o.HeaderName = "X-CSRF-TOKEN"; o.Cookie.SecurePolicy = CookieSecurePolicy.Always; });
    builder.Services.Configure<FormOptions>(o =>
    {
        o.MultipartBodyLengthLimit = settings.MaxBytes + 65536;
        o.MultipartHeadersLengthLimit = 8192;
        o.ValueLengthLimit = 4096;
        o.ValueCountLimit = 12;
    });
    builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = settings.MaxBytes + 65536);
    builder.Services.AddRateLimiter(o =>
    {
        o.RejectionStatusCode = 429;
        o.AddPolicy("Login", context => RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new() { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
    });

    var app = builder.Build();
    app.UseExceptionHandler(handler => handler.Run(async context =>
    {
        context.Response.StatusCode = 500;
        await context.Response.WriteAsync(UiText.T("De server kan het verzoek tijdelijk niet verwerken."));
    }));
    if (!local) app.UseHsts();
    app.Use(async (context, next) =>
    {
        var ip = context.Connection.RemoteIpAddress;
        if (local && (ip is null || !IPAddress.IsLoopback(ip) &&
            (scannerSubnet?.Contains(ip) != true || context.Request.Path.StartsWithSegments("/admin") ||
             context.Request.Path.StartsWithSegments("/api/demo"))))
        {
            context.Response.StatusCode = 403;
            return;
        }
        if (!context.Request.IsHttps)
        {
            context.Response.StatusCode = 403;
            return;
        }
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers["Content-Security-Policy"] =
            "default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; font-src 'self' blob:; img-src 'self' blob:; object-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
        context.Response.Headers.CacheControl = "no-store";
        await next();
    });
    var staticTypes = new FileExtensionContentTypeProvider();
    staticTypes.Mappings[".webmanifest"] = "application/manifest+json";
    staticTypes.Mappings[".mjs"] = "text/javascript";
    staticTypes.Mappings[".bcmap"] = "application/octet-stream";
    staticTypes.Mappings[".pfb"] = "application/octet-stream";
    staticTypes.Mappings[".icc"] = "application/vnd.iccprofile";
    app.UseStaticFiles(new StaticFileOptions { ContentTypeProvider = staticTypes });
    app.UseRouting();
    app.UseAuthentication();
    app.UseRequestLocalization(AppLanguages.RequestOptions());
    app.UseAuthorization();
    // Only password submissions consume the login budget.
    app.UseWhen(ctx => HttpMethods.IsPost(ctx.Request.Method) && string.Equals(ctx.Request.Path, "/Login", StringComparison.OrdinalIgnoreCase),
        branch => branch.UseRateLimiter());
    app.MapRazorPages();

    var api = app.MapGroup("/api").RequireAuthorization("DossierBekijken");
    api.MapGet("/status", (MonitorService monitor, Catalog catalog) =>
    {
        var state = monitor.State;
        var cache = catalog.State;
        var color = state.Share != true || state.Odoo is null || state.Odoo == false && cache.Count == 0 ? "red" :
            state.Odoo is false ? "orange" : "green";
        return Results.Ok(new { color, state.Share, state.Odoo, state.CheckedAt, cache.Count, cache.LastSuccess, cache.Failed });
    });

    api.MapGet("/dossiers/{id:int}/bestand", (int id, string name, bool? download, Catalog catalog, DossierStore store, HttpContext context) =>
    {
        var product = catalog.Get(id) ?? (local && settings.Odoo.UseInDevelopment ? DemoSource.LocalProductForUpload(id) : null);
        if (product is null || Article.Normalize(product.Reference) is not { } article)
            return Results.NotFound();
        try
        {
            if (store.Open(article, name) is not { } result) return Results.NotFound();
            return Results.File(result.Stream, result.File.Mime,
                fileDownloadName: download == true || result.File.Kind == "download" ? result.File.Name : null,
                enableRangeProcessing: true);
        }
        catch (ShareException) { return Results.Text(UiText.T("Dossieropslag tijdelijk onbereikbaar."), statusCode: 503); }
    });

    api.MapPost("/dossiers/{id:int}/foto", async (int id, HttpContext context, IAntiforgery anti, Catalog catalog,
        PhotoUploads uploads, CancellationToken ct) =>
    {
        var user = context.User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var request = context.Request;
        var validKey = Guid.TryParseExact(request.Headers["X-Upload-Id"], "D", out var key) && key != Guid.Empty;
        if (!validKey) key = Guid.NewGuid();
        var product = catalog.Get(id) ?? (local ? DemoSource.LocalProductForUpload(id) : null);
        var article = product is null ? "" : Article.Normalize(product.Reference) ?? "";
        UploadResult result;
        try
        {
            if (!request.Headers.ContainsKey("X-CSRF-TOKEN")) throw new AntiforgeryValidationException("Token ontbreekt.");
            await anti.ValidateRequestAsync(context);
            if (!validKey || !request.HasFormContentType)
                result = uploads.Reject(key, user, article, 400, "De upload is ongeldig.");
            else if (product is null)
                result = uploads.Reject(key, user, article, 404, "Zoek het artikel opnieuw voordat je een foto opslaat.");
            else
            {
                var form = await request.ReadFormAsync(ct);
                if (form.Files.Count != 1 || form.Files.GetFile("photo") is not { } photo)
                    result = uploads.Reject(key, user, article, 400, "Kies één foto.");
                else result = await uploads.Upload(key, user, product, photo, ct);
            }
        }
        catch (AntiforgeryValidationException)
        {
            result = uploads.Reject(key, user, article, 403, "Vernieuw de pagina voordat je opnieuw probeert.");
        }
        catch (Exception ex) when (ex is InvalidDataException or BadHttpRequestException)
        {
            result = uploads.Reject(key, user, article, 400, "De foto is te groot of de upload is ongeldig.");
        }
        return Results.Json(new { Message = UiText.T(result.Message), result.File }, statusCode: result.Status);
    });

    if (local)
        api.MapPost("/demo/refresh", async (HttpContext context, IAntiforgery anti, Catalog catalog, CancellationToken ct) =>
        {
            await anti.ValidateRequestAsync(context);
            await catalog.Refresh(ct);
            return Results.Ok();
        });

    var coordinator = app.Services.GetRequiredService<RestartCoordinator>();
    app.Lifetime.ApplicationStarted.Register(restart.Confirm);
    await app.RunAsync(ct);
    return (0, coordinator.Requested);
}
