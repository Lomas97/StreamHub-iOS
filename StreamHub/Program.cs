using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.EntityFrameworkCore;
using StreamHub.Components;
using StreamHub.Data;
using StreamHub.Services;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Options;


// Datos y configuración fuera de la carpeta de instalación (editable sin tocar el despliegue).
var dataDir = Environment.GetEnvironmentVariable("STREAMHUB_DATA")
    ?? (OperatingSystem.IsWindows() ? @"C:\StreamHubData" : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StreamHub"));
if (args.Length > 0 && args[0] is "--export-transfer" or "--import-transfer" or "--merge-transfer-history")
{
    Environment.ExitCode = PortableTransfer.Run(args, dataDir);
    return;
}

var restoring = args.Length == 2 && args[0] == "--restore-backup";
var builder = WebApplication.CreateBuilder(restoring ? [] : args);
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);

var configDir = Path.Combine(dataDir, "Configuracion");
Directory.CreateDirectory(configDir);
var dbPath = Path.Combine(dataDir, "streamhub-perfiles.db");
using var lanServer = new LanServer(configDir, !builder.Configuration.GetValue("Features:PersonalShortcuts", true));
if (!restoring) lanServer.Configure(builder);
builder.Services.AddSingleton(lanServer);
var syncPath = Path.Combine(configDir, "streamhub.sync.json");
using var databaseLock = DatabaseRestore.Lock(dbPath);
var contentRoot = builder.Environment.ContentRootPath;
var workspaceRoot = File.Exists(Path.Combine(contentRoot, "StreamHub.slnx")) ? contentRoot :
    Directory.GetParent(contentRoot)?.FullName;
var transfer = new ServerTransfer(dataDir, workspaceRoot is not null && File.Exists(Path.Combine(workspaceRoot, "StreamHub.slnx"))
    ? Path.Combine(workspaceRoot, "streamhub.settings.json") : null);
if (!restoring) transfer.Apply();
builder.Services.AddSingleton(transfer);
if (workspaceRoot is not null && File.Exists(Path.Combine(workspaceRoot, "StreamHub.slnx")))
    builder.Configuration.AddJsonFile(Path.Combine(workspaceRoot, "streamhub.settings.json"), optional: true, reloadOnChange: true);
builder.Configuration.AddJsonFile(Path.Combine(configDir, "streamhub.settings.json"), optional: true, reloadOnChange: true);
builder.Configuration.AddJsonFile(syncPath, optional: true, reloadOnChange: true);
builder.Configuration["ConnectionStrings:DefaultConnection"] = $"DataSource={dbPath};Cache=Shared";

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection") ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");
builder.Services.AddDbContextFactory<ApplicationDbContext>(options =>
    options.UseSqlite(connectionString));
builder.Services.AddScoped(sp => sp.GetRequiredService<IDbContextFactory<ApplicationDbContext>>().CreateDbContext());
builder.Services.AddMemoryCache();
builder.Services.AddSingleton(_ => new RemoteConfiguration(builder.Configuration, configDir,
    builder.Configuration.GetValue("Features:PersonalShortcuts", true) ? "personal" : "friends",
    builder.Configuration["Distribution:Platform"] ?? "web",
    Version.TryParse(builder.Configuration["Distribution:Version"], out var version)
        ? version : typeof(Program).Assembly.GetName().Version!,
    builder.Configuration.GetValue<long>("Distribution:Build"),
    builder.Configuration["Distribution:Channel"] ?? "stable"));
builder.Services.AddHostedService<RemoteConfigurationWorker>();
builder.Services.AddHttpClient("OscarArchive");
builder.Services.AddSingleton(sp => new OscarArchive(sp.GetRequiredService<IHttpClientFactory>().CreateClient("OscarArchive"),
    dataDir, sp.GetRequiredService<ILogger<OscarArchive>>()));
builder.Services.AddHttpClient<OscarSeasonStatus>(client => client.Timeout = TimeSpan.FromSeconds(5));
if (builder.Configuration["Security:DataProtectionKeyDirectory"] is { Length: > 0 } keyDirectory)
{
    var directory = new DirectoryInfo(Path.GetFullPath(keyDirectory));
    if (!directory.Exists) directory.Create();
    if (!OperatingSystem.IsWindows())
        File.SetUnixFileMode(directory.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    var protection = builder.Services.AddDataProtection().PersistKeysToFileSystem(directory)
        .SetApplicationName("StreamHub");
    if (builder.Configuration["Security:DataProtectionCertificatePath"] is { Length: > 0 } certificatePath)
    {
        var certificate = X509CertificateLoader.LoadPkcs12FromFile(certificatePath,
            builder.Configuration["Security:DataProtectionCertificatePassword"], X509KeyStorageFlags.EphemeralKeySet);
        protection.ProtectKeysWithCertificate(certificate);
    }
    else if (OperatingSystem.IsWindows()) protection.ProtectKeysWithDpapi();
}
builder.Services.AddSingleton<CuevanaLinkResolver>();
builder.Services.AddHttpClient<CuevanaMovieService>(client => client.Timeout = TimeSpan.FromSeconds(8))
    .ConfigurePrimaryHttpMessageHandler(CuevanaHttpTransport.Create);
builder.Services.AddTransient<EmbedDiagnostics>();
builder.Services.AddSingleton<AlfaProviderCatalog>();
foreach (var host in EmbedDiagnostics.ProbeHosts)
{
    builder.Services.AddHttpClient(host, client => client.Timeout = TimeSpan.FromSeconds(6))
        .ConfigurePrimaryHttpMessageHandler(() => CuevanaHttpTransport.CreateFor(host))
        .RemoveAllLoggers();
}
builder.Services.Configure<TmdbOptions>(builder.Configuration.GetSection(TmdbOptions.SectionName));
builder.Services.AddSingleton(new SetupConfiguration(builder.Configuration, Path.Combine(configDir, "streamhub.settings.json")));
builder.Services.AddHttpClient("SetupTmdb", client => client.Timeout = TimeSpan.FromSeconds(8))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .RemoveAllLoggers();
builder.Services.Configure<HDFullOptions>(builder.Configuration.GetSection(HDFullOptions.SectionName));
builder.Services.AddHttpClient("HDFullDomains", client =>
    {
        client.Timeout = TimeSpan.FromSeconds(12);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/130 Safari/537.36");
    })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        AllowAutoRedirect = true,
        AutomaticDecompression = DecompressionMethods.All
    });
builder.Services.AddSingleton<IHDFullDomainProvider, HDFullDomainProvider>();
builder.Services.AddSingleton(sp => new HDFullAccountStore(
    sp.GetRequiredService<IDbContextFactory<ApplicationDbContext>>(), HDFullKeyRing.Create(dataDir)));
builder.Services.AddScoped<IHDFullClient, HDFullClient>();
builder.Services.AddMediaSourceProviders(builder.Configuration);
builder.Services.AddSingleton<StreamingProviderDiagnostics>();
builder.Services.AddSingleton<SubDlClient>();
builder.Services.AddSingleton<OpenSubtitlesClient>();
foreach (var host in new[] { SubDlClient.SearchHost, SubDlClient.DownloadHost, OpenSubtitlesClient.ApiHost, OpenSubtitlesClient.FileHost })
{
    builder.Services.AddHttpClient(host, client => client.Timeout = TimeSpan.FromSeconds(8))
        .ConfigurePrimaryHttpMessageHandler(() => CuevanaHttpTransport.CreateFor(host))
        .RemoveAllLoggers();
}
builder.Services.AddScoped<MediaSources>();
builder.Services.AddScoped<StreamResolver>();
builder.Services.AddScoped<ProviderPreferences>();
builder.Services.AddScoped<ProfileExperienceStore>();
builder.Services.AddScoped<PlaybackSegments>();
builder.Services.AddHttpClient<IntroDbClient>(client => client.Timeout = TimeSpan.FromSeconds(6))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddScoped<PersonalListService>();
builder.Services.AddScoped<CatalogNotifications>();
builder.Services.AddSingleton<ProviderMeasurements>();
builder.Services.AddSingleton<TmdbRequests>();
builder.Services.AddHttpClient<TmdbClient>((sp, client) =>
    {
        var opt = sp.GetRequiredService<IOptionsMonitor<TmdbOptions>>().CurrentValue;
        client.BaseAddress = new Uri(opt.BaseUrl);
        if (!string.IsNullOrWhiteSpace(opt.ApiToken))
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opt.ApiToken);
        }
    })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .AddStandardResilienceHandler(o =>
    {
        o.Retry.MaxRetryAttempts = 3;
        o.Retry.BackoffType = Polly.DelayBackoffType.Exponential;
        o.Retry.UseJitter = true;
    });

builder.Services.AddScoped<ITmdbClient>(sp => sp.GetRequiredService<TmdbClient>());
builder.Services.AddScoped<IActiveProfileService, ActiveProfileService>();
builder.Services.AddScoped<IProfileService, ProfileService>();
builder.Services.AddScoped<ILibraryService, LibraryService>();
builder.Services.AddScoped<WatchlistCardState>();
builder.Services.AddScoped<IProgressService, ProgressService>();
builder.Services.AddScoped<IMediaLookupService, MediaLookupService>();
builder.Services.AddSingleton<LibrarySyncEndpoint>();
builder.Services.AddSingleton<LibrarySyncLocalStore>();
builder.Services.AddSingleton<LibrarySyncNotifications>();
builder.Services.AddDataProtection();
builder.Services.AddSingleton<LibrarySyncLinks>();
builder.Services.AddHostedService<LibrarySyncWorker>();
builder.Services.AddSingleton(new AvatarStore(dataDir));

var cuevanaLocalTest = builder.Environment.IsDevelopment() &&
    builder.Configuration.GetValue<bool>("Cuevana:LocalIframeDiagnostic");
var hdfullLocalTest = builder.Environment.IsDevelopment() &&
    builder.Configuration.GetValue<bool>("HDFull:LocalIframeDiagnostic");
builder.Services.AddSingleton(new CuevanaLocalDiagnostics(cuevanaLocalTest, hdfullLocalTest));
var app = builder.Build();
app.Use(LocalAccess.EnforceAsync);

using (var scope = app.Services.CreateScope())
{
    var database = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database;
    if (restoring)
    {
        try { Environment.ExitCode = DatabaseRestore.Guide(dbPath, args[1], database.GetMigrations().ToArray()); }
        catch (Exception ex) when (ex is IOException or Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(ex.Message);
            Environment.ExitCode = 1;
        }
        return;
    }
    if (File.Exists(dbPath) && new FileInfo(dbPath).Length > 0 && database.GetPendingMigrations().Any())
    {
        DatabaseBackup.Create(dbPath, Path.Combine(dataDir, "Backups"));
        app.Logger.LogInformation("Copia de seguridad de SQLite verificada antes de actualizar el esquema.");
    }
    database.Migrate();
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
if (!lanServer.Listening) app.UseHttpsRedirection();

app.Use(async (context, next) =>
{
    context.Response.Headers.TryAdd("X-Content-Type-Options", "nosniff");
    context.Response.Headers.TryAdd("Referrer-Policy", "strict-origin-when-cross-origin");
    context.Response.Headers.TryAdd("Content-Security-Policy", "frame-ancestors 'self'");
    await next(context);
});

app.UseAntiforgery();

app.Use(async (context, next) =>
{
    if (context.Request.Path == "/inicializacion")
        context.Response.Headers.CacheControl = "no-store";
    if (HttpMethods.IsGet(context.Request.Method) &&
        context.GetEndpoint()?.Metadata.GetMetadata<ComponentTypeMetadata>() is { Type: var page } &&
        page != typeof(StreamHub.Components.Pages.Inicializacion) &&
        page != typeof(StreamHub.Components.Pages.AjustesServidor) &&
        context.Request.Path != "/Error" &&
        !context.RequestServices.GetRequiredService<SetupConfiguration>().HasCatalog)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Redirect("/inicializacion");
        return;
    }
    await next(context);
});

app.MapPost("/inicializacion/guardar", SetupConfiguration.SaveStepAsync);
app.MapPost("/api/library-sync/{profile}", LibrarySyncEndpoint.ExchangeAsync);
app.MapPost(LanServer.PcRoute, (HttpContext context, LanServer lan) => lan.SignInAsync(context));
app.MapPost(ServerSettingsEndpoint.Path + "/{action}", ServerSettingsEndpoint.HandleAsync);
app.MapGet("/api/catalogo/{type}/{id:int}/avance", CatalogTrailer.GetAsync);
app.MapGet("/api/version", (HttpContext context, RemoteConfiguration distribution) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return distribution.Platform == "web"
        ? Results.Ok(new { version = distribution.InstalledVersion.ToString(), build = distribution.InstalledBuild })
        : Results.NotFound();
});
app.MapStaticAssets();
app.MapGet("/avatares/{file}", (string file, AvatarStore store) =>
{
    var path = Path.Combine(store.Folder, Path.GetFileName(file));
    return File.Exists(path) ? Results.File(path, "image/" + Path.GetExtension(path).TrimStart('.').Replace("jpg", "jpeg")) : Results.NotFound();
});
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

if (Environment.GetEnvironmentVariable("STREAMHUB_PARENT_CONTROL") == "stdin")
{
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        if (Environment.GetEnvironmentVariable("STREAMHUB_UPDATE_PROBE") == "1")
        {
            var addresses = app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>()
                .Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()?.Addresses;
            var address = addresses?.FirstOrDefault(value => Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
                uri.Scheme == "http" && uri.Host == "127.0.0.1" && uri.Port > 0);
            if (address is not null)
            {
                var report = Path.Combine(dataDir, "update-probe.url");
                File.WriteAllText(report + ".tmp", address);
                File.Move(report + ".tmp", report, overwrite: true);
            }
        }
        _ = Task.Run(async () =>
        {
            try
            {
                if (await Console.In.ReadLineAsync(app.Lifetime.ApplicationStopping) == "shutdown")
                    app.Lifetime.StopApplication();
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
        });
    });
}
app.Run();
