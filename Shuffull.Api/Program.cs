using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using NLog.Web;
using Shuffull.Api.Configuration;
using Shuffull.Api.Extensions;
using Shuffull.Api.Hubs;
using Shuffull.Api.Services;
using Shuffull.Api.Services.Alerts;
using Shuffull.Api.Services.FileStorage;
using Shuffull.Api.Services.SourceSearch;
using Shuffull.Api.Tools.Authorization;
using Shuffull.Core.Authentication;
using Shuffull.Core.Behaviors;
using Shuffull.Core.Persistence;
using Shuffull.Core.Persistence.Repositories;
using Shuffull.Core.Services;
using Shuffull.Metadata.Tools;
using Shuffull.Metadata.Models;

var builder = WebApplication.CreateBuilder(args);

// Single host: thin JSON CQRS API + the background song-import/AI pipeline + static music/album-art
// serving + the EF migrations (applied on startup). There is no server-rendered UI — a dedicated
// website will consume this API later.
builder.Services.AddShuffullControllers();

// --- Auth (JWT) ---------------------------------------------------------------------------------
builder.Services.AddScoped<JwtHelper>();
// Lets Shuffull.Core's user slices issue tokens without referencing API/JWT types.
builder.Services.AddScoped<IAuthTokenGenerator, JwtAuthTokenGenerator>();
// Exposes the request's authenticated user (attached by JwtMiddleware) to the Core role-authorization
// behavior without Core depending on HttpContext.
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, CurrentUser>();

// --- Persistence --------------------------------------------------------------------------------
// The shared ShuffullContext lives in Shuffull.Core, but the EF migrations now live in this
// assembly (Migrations/), so EF must be told where to find them.
builder.Services.AddDbContext<ShuffullContext>(options =>
{
    options.UseNpgsql(
        builder.Configuration.GetConnectionString("Shuffull"),
        npgsql => npgsql.MigrationsAssembly("Shuffull.Api"));
});

// Expose the concrete ShuffullContext as the base DbContext so Shuffull.Core's generic
// UnitOfWork/Repository (which depend only on DbContext) resolve the request-scoped context.
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<ShuffullContext>());
builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();

// --- CQRS pipeline (mirrors the Sociallite backend) ---------------------------------------------
// MediatR handlers + FluentValidation validators are discovered from Shuffull.Core, where every
// feature slice lives. ValidationBehavior runs the validators before each handler and short-circuits
// to Result.Error on failure.
var coreAssembly = typeof(ValidationBehavior<,>).Assembly;
builder.Services.AddValidatorsFromAssemblies(new[] { coreAssembly });
builder.Services.AddMediatR(cfg =>
{
    cfg.RegisterServicesFromAssemblies(coreAssembly);
    cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
    // Runs after validation: enforces [RequiresRole] on a request before its handler executes.
    cfg.AddOpenBehavior(typeof(RoleAuthorizationBehavior<,>));
});

// --- Song import / metadata pipeline ------------------------------------------------------------
builder.Services.AddSingleton<IFileStorageService, LocalFileStorageService>();
// Shared intake path used by both the folder importer and the HTTP ingestion endpoint (scoped: uses ShuffullContext).
builder.Services.AddScoped<SongImportIntakeService>();
builder.Services.AddHostedService<TagImporterService>();
builder.Services.TryAddAIService(builder.Configuration);
// Relative model strengths (AI:ModelStrengths -> { "model-name": int }), provider-neutral. Drives the
// "is this song's TagModel stale vs the current strong model?" decision for re-tagging. Missing section =>
// empty map => nothing is ever considered stale (fail-safe).
builder.Services.AddSingleton(new ModelStrengths(
    builder.Configuration.GetSection("AI:ModelStrengths").Get<Dictionary<string, int>>()));
// Flags weak-tagged songs on the sync payloads (SongDto.TagsStale) so the app can promote them on like,
// mirroring the exploratory promote flow. Same fail-safe as the re-tag paths.
builder.Services.AddSingleton<Shuffull.Core.Tools.TagStalenessJudge>();
// On-demand re-tag of a single song from its stored inputs (model upgrades, exploratory promotion).
builder.Services.AddSingleton<IAuditionPromotionService, AuditionPromotionService>();
builder.Services.AddSingleton<ISongEnrichmentService, SongEnrichmentService>();
// Deletes a purged song's stored media (audio + album art); used by PurgedSongMediaSweepService once a tombstone's grace window has passed.
builder.Services.AddSingleton<SongMediaStore>();
builder.Services.AddSingleton<ISongMediaStore>(sp => sp.GetRequiredService<SongMediaStore>());
// Stats the same two files for GET /api/v1/songs/sizes (Shuffull#150).
builder.Services.AddSingleton<ISongMediaSizes>(sp => sp.GetRequiredService<SongMediaStore>());
builder.Services.AddSingleton<IArtistArtStore, ArtistArtStore>();
builder.Services.AddHostedService<PurgedSongMediaSweepService>();
builder.Services.AddHostedService<SongImportService>();
builder.Services.AddHostedService<ExternalSongImporterService>();

// --- Cross-device playback ---------------------------------------------------------------------
// Playback sessions + the /hubs/playback live channel (Shuffull#6). The hub's presence map is in memory, so this
// assumes one API instance. The prune drops sessions untouched for 30 days.
builder.Services.AddPlaybackChannel();
builder.Services.AddHostedService<PlaybackSessionPruneService>();

// --- Alexa skill (Shuffull#157) ------------------------------------------------------------------
// Account linking (/oauth/authorize, /oauth/token) for clients listed under OAuth:Clients (env only; none = off),
// and the signed, short-lived song links speakers stream from (/api/v1/stream). Codes live in memory: one instance.
builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddSingleton<Shuffull.Api.Services.OAuth.OAuthCodeStore>();
builder.Services.AddSingleton<StreamLinks>();
builder.Services.AddSingleton<IStreamLinks>(sp => sp.GetRequiredService<StreamLinks>());
builder.Services.AddSingleton<IShuffleRandom, SystemShuffleRandom>();

// --- Song request search -----------------------------------------------------------------------
// Relays the app's song search to the producer (Shuffull#58). Off, with no outbound call, until
// Shuffull:SongRequests:BaseUrl and :Key are set (env Shuffull__SongRequests__BaseUrl / __Key).
builder.Services.AddSourceSearch(builder.Configuration);

// --- Alerts -------------------------------------------------------------------------------------
// Email the owner when the funnel goes quiet, a Keep is refused, kept songs never get tagged or the media sweep
// fails (Shuffull#75). Without Alerts:ResendApiKey + Alerts:To (env only; this repo is public) alerts are logged.
builder.Services.AddAlerts(builder.Configuration);

// --- CORS ---------------------------------------------------------------------------------------
// The mobile app is React Native, which does not enforce the same-origin policy, so this API never needed
// CORS. The desktop and browser builds run in a real browser engine and do: without it every call fails as
// an opaque "Network Error", and a JSON POST is preflighted — which this server answered with 405 because
// no CORS middleware existed to handle OPTIONS.
//
// Origins are configured, never wildcarded: the API is authenticated, and a blanket allow would let any
// page the user happens to visit talk to it. The desktop shell's origin is the default because it is a
// fixed constant of that build (Electron serves the app over the app:// scheme).
const string ShuffullCorsPolicy = "ShuffullClients";
var corsOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
corsOrigins = corsOrigins.Where(o => !string.IsNullOrWhiteSpace(o)).ToArray();
if (corsOrigins.Length == 0)
{
    corsOrigins = ["app://local"];
}

builder.Services.AddCors(options =>
{
    options.AddPolicy(ShuffullCorsPolicy, policy => policy
        .WithOrigins(corsOrigins)
        .AllowAnyHeader()
        .AllowAnyMethod());
    // Deliberately no AllowCredentials: auth travels as a bearer token in a header, not a cookie, so
    // credentialed requests are unnecessary here.
});

// --- Logging ------------------------------------------------------------------------------------
builder.Logging.ClearProviders();
builder.Host.UseNLog();

var app = builder.Build();

// A tier model missing from AI:ModelStrengths makes every consumer fail SAFE and SILENT — likes stop queuing
// strong re-tags, nothing reads TagsStale — which is how prod's strong tier went dark unnoticed (Shuffull#36).
// Say so once at boot. The "Shuffull.Startup" logger is routed to the console in nlog.config, so this shows in
// `docker logs`; ordinary app logs only reach the log files.
Shuffull.Core.Tools.TierModelConfiguration.WarnOnUnregisteredModels(
    app.Configuration,
    app.Services.GetRequiredService<ModelStrengths>(),
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Shuffull.Startup"));

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see
    // https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

// TODO: Move into its own file, and abstract the file access layer.
var filesConfig = builder.Configuration.GetSection(ShuffullFilesConfiguration.FilesConfigurationSection).Get<ShuffullFilesConfiguration>()
    ?? throw new InvalidOperationException("Files configuration is not set.");

Directory.CreateDirectory(filesConfig.FailedImportDirectory);
Directory.CreateDirectory(filesConfig.MusicRootDirectory);
Directory.CreateDirectory(filesConfig.ManualSongImportDirectory);
Directory.CreateDirectory(filesConfig.SongImportDirectory);
Directory.CreateDirectory(filesConfig.ExternalSongImportDirectory);
Directory.CreateDirectory(filesConfig.SavedAiResponsesDirectory);
Directory.CreateDirectory(filesConfig.AlbumArtDirectory);
Directory.CreateDirectory(filesConfig.ResolvedArtistArtDirectory);

if (!File.Exists(filesConfig.GenresFile))
{
    // Seed a new deployment's genres file from the canonical list shared with the producer
    // (Shuffull.Metadata), not an empty list, so AI genre tagging has a vocabulary out of the box.
    // An existing file is left untouched, so local edits to the list are preserved. Genres added to the canonical
    // list later still reach the database: TagImporterService imports the canonical list alongside this file.
    File.WriteAllText(filesConfig.GenresFile, GenresFile.CanonicalJson);
}

app.UseHttpsRedirection();

// Static serving of the music library and album art (no wwwroot — there is no UI).
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(filesConfig.MusicRootDirectory),
    RequestPath = "/music"
});
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(filesConfig.AlbumArtDirectory),
    RequestPath = "/albumart"
});
// Artist photos (shuffull-workspace#183), named by content hash like album art.
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(filesConfig.ResolvedArtistArtDirectory),
    RequestPath = "/artistart"
});

app.UseRouting();

// Must sit after UseRouting and BEFORE the auth middleware: a CORS preflight is an unauthenticated OPTIONS
// request that carries no bearer token, so anything that rejects it earlier turns every cross-origin call
// into an opaque "Network Error" on the client.
app.UseCors(ShuffullCorsPolicy);

// Resolves the bearer token (if any) to HttpContext.Items[JwtMiddleware.UserKey] for the [Authorize] filter.
app.UseMiddleware<JwtMiddleware>();
// The playback hub's own sign-in check: the [Authorize] filter is MVC-only.
app.UsePlaybackHubSignIn();

app.UseAuthorization();

app.MapControllers();
app.MapPlaybackHub();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ShuffullContext>();
    db.Database.Migrate();
}

app.Run();
