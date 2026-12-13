using System.Net;
using ImageFlow;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
var desktop = OperatingSystem.IsWindows() && File.Exists(Path.Combine(AppContext.BaseDirectory, "appsettings.Desktop.json"));
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = desktop ? AppContext.BaseDirectory : null
});
if (desktop)
{
    var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    if (string.IsNullOrEmpty(localData)) throw new InvalidOperationException("Windows Local AppData is unavailable.");
    builder.Configuration.AddJsonFile("appsettings.Desktop.json", optional: false, reloadOnChange: false);
    builder.Configuration["Engine:DataDirectory"] = Path.Combine(localData, "ImageFlow", "data");
}
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false)
    .AddEnvironmentVariables().AddCommandLine(args);
var desktopPort = desktop ? builder.Configuration.GetValue("Desktop:Port", 5090) : 0;
if (desktop) builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, desktopPort));
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole();
builder.Services.AddSingleton<EngineOptions>(s =>
{
    var o = new EngineOptions();
    var engine = s.GetRequiredService<IConfiguration>().GetSection("Engine");
    engine.Bind(o);
    o.IsDesktop = desktop;
    if (!engine.GetSection("CompatibleCapabilities").Exists()) o.CompatibleCapabilities = o.CompatibleDefaults;
    o.DataDirectory = Path.GetFullPath(o.DataDirectory, s.GetRequiredService<IWebHostEnvironment>().ContentRootPath);
    Directory.CreateDirectory(Path.Combine(o.DataDirectory, "images"));
    return o;
});
builder.Services.AddSingleton<QueueGate>();
builder.Services.AddScoped<IGenerationRepository, GenerationRepository>();
builder.Services.AddScoped<PromptPlanService>();
builder.Services.AddScoped<JobService>();
builder.Services.AddScoped<TaskReviewService>();
builder.Services.AddScoped<IRuntimeSettingsRepository, RuntimeSettingsRepository>();
builder.Services.AddScoped<RuntimeSettingsService>();
builder.Services.AddScoped<GatewaySettingsService>();
builder.Services.AddSingleton<ILocalCredentialStore, ProtectedCredentialStore>();
var dataProtection = builder.Services.AddDataProtection().SetApplicationName("ImageFlow");
if (OperatingSystem.IsWindows()) dataProtection.ProtectKeysWithDpapi(protectToLocalMachine: true);
builder.Services.AddOptions<KeyManagementOptions>().Configure<EngineOptions>((keyOptions, engine) =>
{
    var directory = ProtectedCredentialStore.PrivateDirectory(engine, "keys");
    keyOptions.XmlRepository = new FileSystemXmlRepository(directory, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
});
builder.Services.AddScoped<IWorkspaceMaintenance, WorkspaceMaintenance>();
builder.Services.AddScoped<IItemMaintenance, ItemMaintenance>();
builder.Services.AddSingleton<ImageStorage>();
builder.Services.AddDbContext<QueueDb>((s, x) => x.UseSqlite($"Data Source={Path.Combine(s.GetRequiredService<EngineOptions>().DataDirectory, "imageflow.db")}"));
builder.Services.AddSingleton<MockProvider>();
builder.Services.AddHttpClient<OpenAiProvider>(c => c.Timeout = TimeSpan.FromMinutes(10))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddSingleton<ProviderRouter>();
builder.Services.AddSingleton<IPromptPlanningProvider>(s => s.GetRequiredService<ProviderRouter>());
builder.Services.AddSingleton<IImageGenerationProvider>(s => s.GetRequiredService<ProviderRouter>());
builder.Services.AddHostedService<QueueWorker>();
builder.Services.AddHostedService<ImageCleanupWorker>();
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddCors(x => x.AddDefaultPolicy(p => p.WithOrigins("http://localhost:4200").AllowAnyHeader().AllowAnyMethod()));
var app = builder.Build();
var options = app.Services.GetRequiredService<EngineOptions>();
using var instance = desktop ? new Semaphore(1, 1, @"Local\ImageFlow.Desktop." + desktopPort) : null;
if (instance != null && !instance.WaitOne(0) && OperatingSystem.IsWindows())
{
    DesktopTray.Open(desktopPort);
    return;
}
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<QueueDb>();
    await db.Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<RuntimeSettingsService>().Initialize(CancellationToken.None);
    await scope.ServiceProvider.GetRequiredService<GatewaySettingsService>().Load(CancellationToken.None);
    await QueueWorker.Recover(db, CancellationToken.None);
}
app.UseExceptionHandler();
app.UseCors();
app.MapOpenApi();
var hasWebRoot = Directory.Exists(Path.Combine(app.Environment.ContentRootPath, "wwwroot"));
if (hasWebRoot)
{
    app.UseDefaultFiles();
    app.UseStaticFiles();
}
app.MapGet("/health", async (QueueDb db) => await db.Database.CanConnectAsync() ? Results.Ok(new { status = "healthy" }) : Results.StatusCode(503));
var api = app.MapGroup("/api/v1");
api.MapSettingsEndpoints();
api.MapWorkspaceEndpoints();
api.MapItemEndpoints();

api.MapPlanEndpoints();
api.MapJobEndpoints();
api.MapTaskEndpoints();
api.MapMediaEndpoints();
api.MapEventEndpoints();
if (hasWebRoot) app.MapFallbackToFile("index.html");
if (desktop && OperatingSystem.IsWindows())
{
    try
    {
        await app.StartAsync();
        DesktopTray.Run(app, desktopPort, builder.Configuration.GetValue("Desktop:OpenBrowser", true));
    }
    catch (Exception error)
    {
        DesktopTray.MessageBoxW(0, error.Message, "ImageFlow", 0x10);
    }
    finally
    {
        await app.StopAsync();
        await app.DisposeAsync();
    }
}
else app.Run();
public partial class Program { }
