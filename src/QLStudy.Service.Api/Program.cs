using System.Diagnostics;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using QLStudy.Application.Common.Tenancy;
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

builder.Services.AddDbContext<QLStudyDbContext>(options =>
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

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}
else
{
    app.UseHttpsRedirection();
}

app.UseCors("AllowAngular");
app.UseAuthentication();
app.UseMiddleware<TenantMiddleware>();

app.Use(async (context, next) =>
{
    var logWriter = context.RequestServices.GetService<ILogWriter>();
    var stopwatch = Stopwatch.StartNew();

    try
    {
        await next();
        stopwatch.Stop();
        var status = context.Response.StatusCode;
        var msg = $"HTTP {context.Request.Method} {context.Request.Path} responded {status} in {stopwatch.ElapsedMilliseconds}ms";
        logWriter?.Information(msg, string.Empty, "HttpRequest");
    }
    catch (Exception ex)
    {
        stopwatch.Stop();
        var errMsg = $"HTTP {context.Request.Method} {context.Request.Path} failed after {stopwatch.ElapsedMilliseconds}ms";
        logWriter?.Exception(ex, errMsg, "HttpRequest");
        throw;
    }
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
        logger?.Information($"Skipped startup Excel seed because file was not found: {excelPath}", string.Empty, "Program");
        return;
    }

    var seeder = services.GetRequiredService<ExcelSeeder>();
    seeder.Seed(excelPath);
    DbInitializer.Initialize(context);
}
