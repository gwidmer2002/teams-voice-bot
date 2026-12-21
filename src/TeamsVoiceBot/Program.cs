using DotNetEnv;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Logging.EventLog;
using Microsoft.Graph.Communications.Common.Telemetry;
using TeamsVoiceBot;
using TeamsVoiceBot.Bot;
using TeamsVoiceBot.Constants;
using TeamsVoiceBot.Media;
using TeamsVoiceBot.Media.Speech;
using TeamsVoiceBot.Security;
using TeamsVoiceBot.Util;

var contentRoot = AppContext.BaseDirectory;
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = contentRoot,
});

// Permet d'exécuter le bot comme service Windows (même binaire en console ou via services.msc).
builder.Host.UseWindowsService(options => options.ServiceName = AppConstants.WindowsServiceName);

// En développement (dotnet run / Visual Studio), les réglages peuvent venir d'un fichier .env.
if (builder.Environment.IsDevelopment())
{
    var envFile = FindEnvFile(contentRoot);
    if (envFile != null)
    {
        Env.Load(envFile);
        // Recharge les variables d'environnement pour prendre en compte celles chargées depuis .env.
        builder.Configuration.AddEnvironmentVariables();
    }
}

// -------------------------------------------------------------------------
// Configuration (section AppSettings, variables AppSettings__*, fichier .env)
// -------------------------------------------------------------------------
var appSettings = builder.Configuration.GetSection(AppSettings.SectionName).Get<AppSettings>() ?? new AppSettings();
appSettings.ApplyLocalDevOverrides();

var settingsErrors = AppSettingsValidation.Validate(appSettings);
if (settingsErrors.Count > 0)
{
    throw new InvalidOperationException(
        "Configuration invalide (section AppSettings, variables d'environnement AppSettings__* ou fichier .env). " +
        "Corrigez les points suivants :" + Environment.NewLine +
        " - " + string.Join(Environment.NewLine + " - ", settingsErrors));
}

builder.Services.AddSingleton(appSettings);

// -------------------------------------------------------------------------
// Kestrel : HTTP derrière ngrok en développement local, HTTPS avec certificat en production
// -------------------------------------------------------------------------
if (appSettings.UseLocalDevSettings)
{
    builder.WebHost.UseUrls($"http://+:{appSettings.BotCallingInternalPort}/");
}
else
{
    var certificate = CertificateLoader.LoadFromStore(appSettings.CertificateThumbprint);
    // HashSet : si les deux ports internes sont identiques, on ne tente pas de lier deux fois le même port.
    var listeningUrls = new HashSet<string>
    {
        $"https://+:{appSettings.BotCallingInternalPort}/",
        $"https://+:{appSettings.BotInternalPort}/",
    };
    builder.WebHost.UseUrls(listeningUrls.ToArray());
    builder.WebHost.ConfigureKestrel(serverOptions =>
    {
        serverOptions.ConfigureHttpsDefaults(listenOptions => listenOptions.ServerCertificate = certificate);
    });
}

// -------------------------------------------------------------------------
// Services
// -------------------------------------------------------------------------
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddHttpClient(AppConstants.LlmHttpClientName, client =>
{
    // Le délai d'attente est piloté par LlmTimeoutSeconds (CancellationTokenSource dans OpenAiConversationService).
    client.Timeout = Timeout.InfiniteTimeSpan;
});

builder.Services.AddSingleton<IGraphLogger>(_ => new GraphLogger(AppConstants.BotName, redirectToTrace: true));
builder.Services.AddSingleton<IBotMediaLogger, BotMediaLogger>();
builder.Services.AddSingleton<ConversationServiceFactory>();
builder.Services.AddSingleton<SpeechEngineFactory>();
builder.Services.AddSingleton<IBotService, BotService>();
builder.Services.AddScoped<ApiKeyAuthFilter>();

// Fournisseurs de journaux maîtrisés : console (console/dev) et journal des événements Windows (service uniquement).
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.AddDebug();
builder.Logging.SetMinimumLevel(LogLevel.Information);
if (OperatingSystem.IsWindows() && WindowsServiceHelpers.IsWindowsService())
{
    builder.Logging.AddEventLog(new EventLogSettings
    {
        SourceName = AppConstants.WindowsServiceName,
        LogName = "Application",
    });
}

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.MapControllers();

var bot = app.Services.GetRequiredService<IBotService>();
try
{
    bot.Initialize();
    await app.RunAsync();
}
finally
{
    // Termine les appels en cours et libère le client Graph Communications.
    await bot.Shutdown();
    PiperTextToSpeech.ShutdownShared();
}

static string? FindEnvFile(string contentRoot)
{
    string[] candidates =
    [
        Path.Combine(Directory.GetCurrentDirectory(), ".env"),
        Path.Combine(contentRoot, ".env"),
    ];

    return candidates.FirstOrDefault(File.Exists);
}
