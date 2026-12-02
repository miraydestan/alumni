using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Alumni.Data;
using Alumni.Logging;
using Alumni.Middleware;
using Alumni.Models;
using Alumni.OutServices.Mailing;
using Alumni.OutServices.Media;

var builder = WebApplication.CreateBuilder(args);

// Load .env file into environment variables if it exists in content root
var envFilePath = Path.Combine(builder.Environment.ContentRootPath, ".env");
if (File.Exists(envFilePath))
{
    foreach (var line in File.ReadAllLines(envFilePath))
    {
        var trimmed = line.Trim();
        if (string.IsNullOrWhiteSpace(trimmed) || trimmed.StartsWith('#'))
            continue;

        var parts = trimmed.Split('=', 2);
        if (parts.Length == 2)
        {
            var key = parts[0].Trim();
            var val = parts[1].Trim().Trim('"').Trim('\'');
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)))
            {
                Environment.SetEnvironmentVariable(key, val);
            }
        }
    }

    // Re-register environment variables so .env values (e.g., Mailtrap__*) bind into IConfiguration
    builder.Configuration.AddEnvironmentVariables();
}

// Construct database connection string securely:
// Environment variables (from .env or system) take precedence over appsettings.
var configuredConn = builder.Configuration.GetConnectionString("DefaultConnection");
var connBuilder = !string.IsNullOrWhiteSpace(configuredConn)
    ? new NpgsqlConnectionStringBuilder(configuredConn)
    : new NpgsqlConnectionStringBuilder();

var envHost = Environment.GetEnvironmentVariable("POSTGRES_HOST");
var envPort = Environment.GetEnvironmentVariable("POSTGRES_PORT");
var envDb = Environment.GetEnvironmentVariable("POSTGRES_DB");
var envUser = Environment.GetEnvironmentVariable("POSTGRES_USER");
var envPass = Environment.GetEnvironmentVariable("POSTGRES_PASSWORD");

if (!string.IsNullOrWhiteSpace(envHost))
    connBuilder.Host = envHost;
else if (string.IsNullOrWhiteSpace(connBuilder.Host))
    connBuilder.Host = "localhost";

if (!string.IsNullOrWhiteSpace(envPort) && int.TryParse(envPort, out var parsedPort))
    connBuilder.Port = parsedPort;
else if (connBuilder.Port == 0)
    connBuilder.Port = 5432;

if (!string.IsNullOrWhiteSpace(envDb))
    connBuilder.Database = envDb;
else if (string.IsNullOrWhiteSpace(connBuilder.Database))
    connBuilder.Database = "alumni_db";

if (!string.IsNullOrWhiteSpace(envUser))
    connBuilder.Username = envUser;
else if (string.IsNullOrWhiteSpace(connBuilder.Username))
    connBuilder.Username = "alumni_user";

if (!string.IsNullOrWhiteSpace(envPass))
    connBuilder.Password = envPass;

var connectionString = connBuilder.ConnectionString;

// Add services to the container.
builder.Services.AddDbContext<AlumniDbContext>(options =>
    options.UseNpgsql(connectionString));

builder.Services.AddScoped<IPasswordHasher<User>, PasswordHasher<User>>();

builder.Services.Configure<MailtrapOptions>(
    builder.Configuration.GetSection(MailtrapOptions.SectionName));
builder.Services.AddScoped<IEmailSender, SmtpEmailSender>();

builder.Services.Configure<CloudinaryOptions>(
    builder.Configuration.GetSection(CloudinaryOptions.SectionName));
builder.Services.PostConfigure<CloudinaryOptions>(options =>
{
    var cloudName = builder.Configuration[CloudinaryOptions.CloudNameEnvKey]
        ?? Environment.GetEnvironmentVariable(CloudinaryOptions.CloudNameEnvKey);
    var apiKey = builder.Configuration[CloudinaryOptions.ApiKeyEnvKey]
        ?? Environment.GetEnvironmentVariable(CloudinaryOptions.ApiKeyEnvKey);
    var apiSecret = builder.Configuration[CloudinaryOptions.ApiSecretEnvKey]
        ?? Environment.GetEnvironmentVariable(CloudinaryOptions.ApiSecretEnvKey);

    if (!string.IsNullOrWhiteSpace(cloudName))
        options.CloudName = cloudName.Trim();
    if (!string.IsNullOrWhiteSpace(apiKey))
        options.ApiKey = apiKey.Trim();
    if (!string.IsNullOrWhiteSpace(apiSecret))
        options.ApiSecret = apiSecret.Trim();
});
builder.Services.AddScoped<IImageStorageService, CloudinaryImageStorageService>();

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Account/Login";
        options.LogoutPath = "/Account/Logout";
        options.AccessDeniedPath = "/Account/AccessDenied";
        options.Cookie.Name = "Alumni.Auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.ExpireTimeSpan = TimeSpan.FromDays(7);
        options.SlidingExpiration = true;
        options.Events = new CookieAuthenticationEvents
        {
            OnRedirectToLogin = async context =>
            {
                if (IsApiOrJsonRequest(context.Request))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    await context.Response.WriteAsJsonAsync(new
                    {
                        statusCode = StatusCodes.Status401Unauthorized,
                        title = "Unauthorized",
                        reason = "Authentication is required to access this resource.",
                        path = context.Request.Path.Value ?? "/"
                    });
                    return;
                }

                context.Response.Redirect(context.RedirectUri);
            },
            OnRedirectToAccessDenied = async context =>
            {
                if (IsApiOrJsonRequest(context.Request))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsJsonAsync(new
                    {
                        statusCode = StatusCodes.Status403Forbidden,
                        title = "Forbidden",
                        reason = "You do not have permission to access this resource.",
                        path = context.Request.Path.Value ?? "/"
                    });
                    return;
                }

                context.Response.Redirect(context.RedirectUri);
            }
        };
    });

builder.Services.AddControllersWithViews();
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<ILoggerProvider, FileErrorLoggerProvider>();
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

// Apply pending EF Core migrations before seeding data.
try
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<AlumniDbContext>();
    await db.Database.MigrateAsync();
}
catch (Exception ex)
{
    var logger = app.Services.GetRequiredService<ILogger<Program>>();
    logger.LogError(ex, "Database migration failed.");
    throw;
}


// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseSwagger();
app.UseSwaggerUI(c =>
{
    c.SwaggerEndpoint("/swagger/v1/swagger.json", "Alumni API V1");
    c.RoutePrefix = "api/swagger";
});

app.UseHttpsRedirection();
app.UseStaticFiles();

app.UseMiddleware<RequestLoggingMiddleware>();
app.UseMiddleware<ServerErrorGuardianMiddleware>();
app.UseMiddleware<NotFoundGuardianMiddleware>();

// Render the custom MVC 404 page for non-API 404 responses while preserving JSON 404 responses for API requests
app.UseWhen(
    context => !context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
        && !context.Request.Headers.Accept.Any(accept =>
            accept is not null && accept.Contains("application/json", StringComparison.OrdinalIgnoreCase)),
    branch =>
    {
        branch.UseStatusCodePagesWithReExecute("/Home/NotFound");
        branch.Use(async (context, next) =>
        {
            await next();
            if (context.Response.StatusCode != StatusCodes.Status404NotFound)
            {
                var statusCodeFeature = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IStatusCodePagesFeature>();
                if (statusCodeFeature is not null)
                {
                    statusCodeFeature.Enabled = false;
                }
            }
        });
    });

// Route root and about requests to HomeController views, and ensure /swagger opens Swagger UI
app.Use(async (context, next) =>
{
    var path = context.Request.Path.Value;
    if (string.IsNullOrEmpty(path) || path == "/")
    {
        context.Request.Path = "/Home/Index";
    }
    else if (path.Equals("/about", StringComparison.OrdinalIgnoreCase))
    {
        context.Request.Path = "/Home/About";
    }
    else if (path.Equals("/swagger", StringComparison.OrdinalIgnoreCase) || path.Equals("/swagger/", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.Redirect("/api/swagger");
        return;
    }
    await next();
});

app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.MapControllers();

// Seed database on startup (idempotent — skips if data already exists)
try
{
    await Alumni.Data.Seeders.DatabaseSeeder.SeedAsync(app.Services);
}
catch (Exception ex)
{
    var logger = app.Services.GetRequiredService<ILogger<Program>>();
    logger.LogError(ex, "Database seeding failed.");
}

app.Run();

static bool IsApiOrJsonRequest(HttpRequest request)
{
    return request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
        || request.Headers.Accept.Any(accept =>
            accept is not null && accept.Contains("application/json", StringComparison.OrdinalIgnoreCase));
}
