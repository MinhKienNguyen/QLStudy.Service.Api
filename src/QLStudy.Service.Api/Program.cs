using System.Diagnostics;
using System.IO.Compression;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using QLStudy.Application.Common.Caching;
using QLStudy.Application.Common.Tenancy;
using QLStudy.Infrastructure.Caching;
using QLStudy.Infrastructure.Data;
using QLStudy.Service.Api.Authentication;
using QLStudy.Service.Api.Configuration;
using QLStudy.Service.Api.Middleware;
using Serilog;
using TLog;
using TLog.Extensions;

var builder = WebApplication.CreateBuilder(args);
builder.AddEnvironmentFiles(args);

var provider = builder.Configuration.GetValue<string>("DatabaseProvider") ?? "Sqlite";
builder.Configuration.ValidateRequiredSecrets(provider);

Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(builder.Configuration)
    .CreateLogger();
builder.AddTLog(builder.Configuration, _ => { });

builder.Services.AddHttpContextAccessor();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<IAppCacheService, AppCacheService>();

builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddProblemDetails();

builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
    options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(["application/json", "application/problem+json"]);
});

builder.Services.Configure<BrotliCompressionProviderOptions>(options =>
{
    options.Level = CompressionLevel.Fastest;
});

builder.Services.Configure<GzipCompressionProviderOptions>(options =>
{
    options.Level = CompressionLevel.Fastest;
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, token) =>
    {
        context.HttpContext.Response.ContentType = "application/json";
        await context.HttpContext.Response.WriteAsJsonAsync(
            new { message = "Bạn thao tác đăng nhập quá nhiều lần. Vui lòng thử lại sau 1 phút." },
            token);
    };

    options.AddPolicy("auth", httpContext =>
    {
        var ipKey = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return RateLimitPartition.GetFixedWindowLimiter(
            ipKey,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 12,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            });
    });
});

builder.Services.AddControllers();
builder.Services.AddOpenApi();
builder.Services.AddScoped<ICurrentTenant, CurrentTenant>();

builder.Services
    .AddAuthentication(options =>
    {
        options.DefaultAuthenticateScheme = QlStudyJwtAuthenticationHandler.SchemeName;
        options.DefaultChallengeScheme = QlStudyJwtAuthenticationHandler.SchemeName;
        options.DefaultForbidScheme = QlStudyJwtAuthenticationHandler.SchemeName;
    })
    .AddScheme<AuthenticationSchemeOptions, QlStudyJwtAuthenticationHandler>(
        QlStudyJwtAuthenticationHandler.SchemeName,
        _ => { });

builder.Services.AddAuthorization();
builder.Services.AddSingleton<IAuthorizationPolicyProvider, ScreenPermissionPolicyProvider>();
builder.Services.AddSingleton<IAuthorizationHandler, ScreenPermissionAuthorizationHandler>();

builder.Services.AddDbContextPool<QLStudyDbContext>(options =>
{
    if (provider.Equals("PostgreSQL", StringComparison.OrdinalIgnoreCase))
    {
        options.UseNpgsql(builder.Configuration.GetConnectionString("PostgresConnection"));
    }
    else
    {
        options.UseSqlite(builder.Configuration.GetConnectionString("SqliteConnection"));
    }
});

builder.Services.AddTransient<ExcelSeeder>();

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? ["http://localhost:4200", "http://localhost:4300"];

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAngular", policy =>
    {
        policy.WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    });
});

var app = builder.Build();
var startupLog = app.Services.GetService<ILogWriter>();
startupLog?.Information("QLStudy backend started", app.Environment.EnvironmentName, "Program");
app.Lifetime.ApplicationStopped.Register(Log.CloseAndFlush);

app.UseExceptionHandler();
app.UseResponseCompression();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}
else
{
    app.UseHttpsRedirection();
}

app.UseCors("AllowAngular");
app.UseRateLimiter();
app.UseAuthentication();
app.UseMiddleware<TenantMiddleware>();

app.Use(async (context, next) =>
{
    var logWriter = context.RequestServices.GetService<ILogWriter>();
    var stopwatch = Stopwatch.StartNew();

    await next();
    stopwatch.Stop();

    var status = context.Response.StatusCode;
    var msg = $"HTTP {context.Request.Method} {context.Request.Path} responded {status} in {stopwatch.ElapsedMilliseconds}ms";
    logWriter?.Information(msg, string.Empty, "HttpRequest");
});

app.UseAuthorization();
app.MapControllers();

InitializeDatabase(app, provider);
app.Run();

static void InitializeDatabase(WebApplication app, string provider)
{
    using var scope = app.Services.CreateScope();
    var services = scope.ServiceProvider;
    var logger = services.GetService<ILogWriter>();
    var context = services.GetRequiredService<QLStudyDbContext>();

    DatabaseSchemaBootstrap.EnsureInitialized(context, provider);
    DbInitializer.Initialize(context);

    var seedExcelOnStartup = app.Configuration.GetValue<bool>("SeedExcelOnStartup");
    if (!seedExcelOnStartup || context.Semesters.Any())
    {
        return;
    }

    var excelPath = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, "..", "lịch dạy.xlsx"));
    if (!File.Exists(excelPath))
    {
        logger?.Information(
            $"Skipped startup Excel seed because file was not found: {excelPath}",
            string.Empty,
            "Program");
        return;
    }

    var seeder = services.GetRequiredService<ExcelSeeder>();
    seeder.Seed(excelPath);
    DbInitializer.Initialize(context);
}
