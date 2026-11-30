using System.ComponentModel.DataAnnotations;
using System.Data;
using Wayhunter.Api.Authorization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Wayhunter.Api.Contracts.Responses;
using Wayhunter.Api.Services.IdentitySocial;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Domain.Modules.IdentitySocial.Enums;
using Wayhunter.Domain.Modules.TravelPlanning.Enums;

namespace Wayhunter.Api.Extensions;

public sealed record AdminLoginRequest(string? Email, string? Password);
public sealed record AdminBrowserSession(string UserId, DateTimeOffset ExpiresAtUtc, string[] Permissions);

public static class AdminBrowserAuthentication
{
    private const string Cookie = "__Host-wayhunter-admin";
    private const string Csrf = "X-Wayhunter-CSRF";

    public static void AddAdminBrowserAuthentication(this WebApplicationBuilder builder)
    {
        if (!builder.Configuration.GetValue<bool>("AdminBrowserAuth:Enabled"))
            return;

        var origins = builder.Configuration.GetSection("AdminBrowserAuth:AllowedOrigins").Get<string[]>() ?? [];
        if (!builder.Configuration.GetValue<bool>("Identity:EnableSharedAuthentication") ||
            origins.Length == 0 || origins.Any(origin => !Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
                uri.Scheme != "https" || uri.UserInfo.Length != 0 ||
                !string.Equals(origin, uri.GetLeftPart(UriPartial.Authority), StringComparison.Ordinal)))
            throw new InvalidOperationException("Admin browser auth requires M1 and exact HTTPS origins.");

        var issuer = builder.Configuration["Authentication:Jwt:Issuer"]!;
        var mobileSecret = builder.Configuration["Authentication:Jwt:SigningSecret"]!;
        var browserKey = Convert.ToBase64String(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(mobileSecret), "Wayhunter.AdminBrowser.v1"u8));
        builder.Services.AddSingleton(_ => new BrowserRuntime(origins, new SignedSessionTokenService(
            issuer, "Wayhunter.AdminBrowser.v1", browserKey)));
        builder.Services.AddScoped<BrowserSessions>();
        builder.Services.AddScoped<AdminBrowserCatalog>();
        builder.Services.AddAntiforgery(options =>
        {
            options.HeaderName = Csrf;
            options.Cookie.Name = "__Host-wayhunter-admin-csrf";
            options.Cookie.Path = "/";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
        });
    }

    public static void UseAdminBrowserReads(this WebApplication app)
    {
        if (app.Services.GetService<BrowserRuntime>() is null ||
            !app.Configuration.GetValue<bool>("AdminBrowserAuth:EnableCatalogReads"))
            return;

        app.Use(async (http, next) =>
        {
            var request = http.Request;
            var operation = http.GetEndpoint()?.Metadata.GetMetadata<AdminBrowserReadAttribute>();
            if (operation is null || !HttpMethods.IsGet(request.Method) ||
                request.Headers.ContainsKey("Authorization") || !request.Cookies.TryGetValue(Cookie, out var token))
            {
                await next(http);
                return;
            }

            http.Response.Headers.CacheControl = "no-store";
            var runtime = http.RequestServices.GetRequiredService<BrowserRuntime>();
            var origin = $"https://{request.Host}";
            if (!request.IsHttps || !runtime.Origins.Contains(origin, StringComparer.Ordinal) ||
                request.Headers.ContainsKey("Origin") && request.Headers.Origin != origin ||
                request.Headers["Sec-Fetch-Site"] == "cross-site")
            {
                await Error(http, 403, "ADMIN_REQUEST_DENIED", "Request denied.").ExecuteAsync(http);
                return;
            }

            var db = http.RequestServices.GetRequiredService<WayhunterSharedDbContext>();
            if (operation.Operation is (AdminBrowserRead.DashboardRegistrations or AdminBrowserRead.DashboardPlannedTrips
                    or AdminBrowserRead.DashboardTripActivityByDistrict) &&
                (!app.Environment.IsDevelopment() || !db.Database.IsSqlServer() ||
                    !AdminBrowserCatalog.IsAllowedRegistrationDatabase(db.Database.GetConnectionString(),
                        app.Configuration["AdminBrowserAuth:DashboardAnalyticsLocalDbInstance"])))
            {
                var message = operation.Operation == AdminBrowserRead.DashboardTripActivityByDistrict
                    ? "District trip analytics is unavailable."
                    : "Registration analytics is unavailable.";
                await Error(http, 503, "ADMIN_UNAVAILABLE", message).ExecuteAsync(http);
                return;
            }

            if (!db.Database.IsSqlServer())
            {
                await Error(http, 503, "ADMIN_UNAVAILABLE", "The Admin service is unavailable.").ExecuteAsync(http);
                return;
            }

            var ct = http.RequestAborted;
            IResult result;
            try
            {
                result = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    db.ChangeTracker.Clear();
                    await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                    var sessions = http.RequestServices.GetRequiredService<BrowserSessions>();
                    var identity = await sessions.AuthorizeAsync(token, ct);
                    if (identity is null)
                        return Error(http, 401, "ADMIN_SESSION_REQUIRED", "Sign in to continue.");
                    if (!await sessions.IsAdminAsync(identity.UserId, ct))
                        return Error(http, 403, "ADMIN_SESSION_DENIED", "Administrator access is unavailable.");

                    var catalog = http.RequestServices.GetRequiredService<AdminBrowserCatalog>();
                    var clock = http.RequestServices.GetRequiredService<TimeProvider>();
                    var read = await catalog.ReadAsync(http, operation.Operation, identity.UserId, clock.GetUtcNow(), ct);
                    await tx.CommitAsync(ct);
                    return read;
                });
            }
            catch (Exception ex) when (ex is SqlException or DbUpdateException or TimeoutException
                or Microsoft.EntityFrameworkCore.Storage.RetryLimitExceededException)
            {
                result = Error(http, 503, "ADMIN_UNAVAILABLE", "The Admin service is unavailable.");
            }
            await result.ExecuteAsync(http);
        });
    }

    public static void MapAdminBrowserAuthentication(this WebApplication app)
    {
        if (app.Services.GetService<BrowserRuntime>() is null)
            return;

        var group = app.MapGroup("/api/admin").AllowAnonymous();
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var request = http.Request;
            var runtime = http.RequestServices.GetRequiredService<BrowserRuntime>();
            http.Response.Headers.CacheControl = "no-store";
            var origin = $"https://{request.Host}";
            var safe = HttpMethods.IsGet(request.Method);
            if (!request.IsHttps || !runtime.Origins.Contains(origin, StringComparer.Ordinal) ||
                (request.Headers.ContainsKey("Origin") || !safe) && request.Headers.Origin != origin ||
                request.Headers["Sec-Fetch-Site"] == "cross-site" ||
                request.Headers.ContainsKey("Authorization"))
                return Error(http, 403, "ADMIN_REQUEST_DENIED", "Request denied.");

            var antiforgery = http.RequestServices.GetRequiredService<IAntiforgery>();
            if (!safe && (!request.Headers.TryGetValue(Csrf, out var token) || token.Count != 1 ||
                !await antiforgery.IsRequestValidAsync(http)))
                return Error(http, 403, "ADMIN_REQUEST_DENIED", "Request denied.");

            try
            {
                return await next(context);
            }
            catch (Exception ex) when (ex is SqlException or DbUpdateException or TimeoutException)
            {
                return Error(http, 503, "ADMIN_UNAVAILABLE", "The Admin service is unavailable.");
            }
        });

        group.MapPost("/auth/login", async (HttpContext http, BrowserSessions sessions,
            BrowserRuntime runtime, CancellationToken ct) =>
        {
            const int maxBytes = 8192;
            if (!http.Request.HasJsonContentType() || http.Request.ContentLength > maxBytes)
                return Error(http, 400, "ADMIN_INVALID_INPUT", "Enter a valid email and password.");
            if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                limit.MaxRequestBodySize = maxBytes;

            AdminLoginRequest? request;
            try
            {
                request = await http.Request.ReadFromJsonAsync<AdminLoginRequest>(ct);
            }
            catch (Exception ex) when (ex is JsonException or BadHttpRequestException)
            {
                return Error(http, 400, "ADMIN_INVALID_INPUT", "Enter a valid email and password.");
            }
            var email = request?.Email?.Trim();
            if (email is not { Length: > 0 and <= 254 } || !new EmailAddressAttribute().IsValid(email) ||
                request?.Password is not { Length: > 0 and <= 1024 })
                return Error(http, 400, "ADMIN_INVALID_INPUT", "Enter a valid email and password.");

            // Fixed buckets bound memory consumption. Use only the transport peer address.
            using var source = runtime.SourceAttempts.AttemptAcquire(http.Connection.RemoteIpAddress?.ToString() ?? "");
            if (!source.IsAcquired) return Throttled(http);
            using var account = runtime.AccountAttempts.AttemptAcquire(email.ToLowerInvariant());
            if (!account.IsAcquired) return Throttled(http);

            var result = await sessions.CreateAsync(email, request.Password, ct);
            if (result is null)
                return Error(http, 401, "ADMIN_SIGN_IN_REJECTED", "Sign-in was rejected.");

            http.Response.Cookies.Append(Cookie, result.Value.Token, CookieOptions(result.Value.Session.ExpiresAtUtc));
            return Results.Ok(result.Value.Session);
        });

        group.MapGet("/auth/session", async (HttpContext http, BrowserSessions sessions, IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            var identity = await sessions.AuthorizeAsync(http.Request.Cookies[Cookie], ct);
            http.Response.Headers[Csrf] = antiforgery.GetAndStoreTokens(http).RequestToken;
            if (identity is null)
                return Error(http, 401, "ADMIN_SESSION_REQUIRED", "Sign in to continue.");

            var session = await sessions.ResolveAsync(identity, ct);
            return session is null
                ? Error(http, 403, "ADMIN_SESSION_DENIED", "Administrator access is unavailable.")
                : Results.Ok(session);
        });


        // Global Dashboard aggregates are available only to an active Admin browser session
        // with an explicit unexpired module grant. Independent opt-in avoids accidental exposure.
        group.MapGet("/dashboard/overview", async (
            HttpContext http, BrowserSessions sessions, WayhunterSharedDbContext db,
            AdminBrowserCatalog catalog, IConfiguration configuration, TimeProvider clock,
            CancellationToken ct) =>
        {
            if (!configuration.GetValue<bool>("AdminBrowserAuth:EnableDashboardOverview") ||
                !configuration.GetValue<bool>("AdminBrowserAuth:EnableCatalogReads") ||
                !db.Database.IsSqlServer())
                return Error(http, 503, "ADMIN_UNAVAILABLE", "Dashboard overview is unavailable.");

            try
            {
                return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    db.ChangeTracker.Clear();
                    await using var transaction = await db.Database.BeginTransactionAsync(
                        IsolationLevel.Serializable, ct);

                    var identity = await sessions.AuthorizeAsync(http.Request.Cookies[Cookie], ct);
                    if (identity is null)
                        return Error(http, 401, "ADMIN_SESSION_REQUIRED", "Sign in to continue.");

                    if (!await sessions.IsAdminAsync(identity.UserId, ct))
                        return Error(http, 403, "ADMIN_SESSION_DENIED", "Administrator access is unavailable.");

                    var now = clock.GetUtcNow();
                    var permissions = await catalog.PermissionsAsync(identity.UserId, now, ct);
                    if (!permissions.Contains(AdminBrowserCatalog.DashboardOverview, StringComparer.Ordinal))
                        return Error(http, 403, "ADMIN_ACCESS_DENIED", "Dashboard access is unavailable.");

                    var verifiedAccounts = await db.Users.AsNoTracking().CountAsync(
                        account => account.Status == UserAccountStatus.Active &&
                            account.VerifiedAtUtc != null &&
                            account.DeletionRequestedAtUtc == null, ct);

                    // The current Trips schema has Draft/Cancelled, not an actual
                    // in-progress journey flag. Count non-cancelled date-window trips.
                    var today = DateOnly.FromDateTime(now.UtcDateTime);
                    var activeTrips = await db.Trips.AsNoTracking().CountAsync(
                        trip => trip.DraftStatus != TripDraftStatus.Cancelled &&
                            trip.StartDate <= today && trip.EndDate >= today, ct);

                    await transaction.CommitAsync(ct);
                    return Results.Ok(new
                    {
                        activeVerifiedAccounts = verifiedAccounts,
                        activeTrips
                    });
                });
            }
            catch (Exception ex) when (ex is SqlException or DbUpdateException or TimeoutException
                or Microsoft.EntityFrameworkCore.Storage.RetryLimitExceededException)
            {
                return Error(http, 503, "ADMIN_UNAVAILABLE", "Dashboard overview is unavailable.");
            }
        });

        group.MapPost("/auth/logout", async (HttpContext http, BrowserSessions sessions, IIdentitySessionRevocationStore revocation,
            TimeProvider clock, CancellationToken ct) =>
        {
            var identity = await sessions.AuthorizeAsync(http.Request.Cookies[Cookie], ct);
            if (identity is null || await revocation.TryRevokeAsync(identity.UserId, identity.SessionId,
                    clock.GetUtcNow(), ct) != SessionRevocationWriteResult.Revoked)
            {
                http.Response.Cookies.Delete(Cookie, CookieOptions());
                return Error(http, 401, "ADMIN_SESSION_REQUIRED", "Sign in to continue.");
            }

            http.Response.Cookies.Delete(Cookie, CookieOptions());
            return Results.NoContent();
        });
    }

    private static IResult Throttled(HttpContext http)
    {
        http.Response.Headers.RetryAfter = "60";
        return Error(http, 429, "ADMIN_THROTTLED", "Try again later.");
    }

    private static IResult Error(HttpContext http, int status, string code, string message) =>
        Results.Json(ApiErrorResponse.Create(code, message, http.TraceIdentifier), statusCode: status);

    private static CookieOptions CookieOptions(DateTimeOffset? expires = null) => new()
    {
        Secure = true, HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/", Expires = expires
    };

    private sealed class BrowserRuntime(string[] origins, SignedSessionTokenService tokens) : IDisposable
    {
        public string[] Origins { get; } = origins;
        public SignedSessionTokenService Tokens { get; } = tokens;
        public PartitionedRateLimiter<string> SourceAttempts { get; } = CreateLimiter(20);
        public PartitionedRateLimiter<string> AccountAttempts { get; } = CreateLimiter(6);

        private static PartitionedRateLimiter<string> CreateLimiter(int limit) =>
            PartitionedRateLimiter.Create<string, int>(key =>
                RateLimitPartition.GetFixedWindowLimiter((int)((uint)StringComparer.Ordinal.GetHashCode(key) % 4096),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = limit, Window = TimeSpan.FromMinutes(1), AutoReplenishment = true
                    }));

        public void Dispose()
        {
            SourceAttempts.Dispose();
            AccountAttempts.Dispose();
        }
    }

    private sealed class BrowserSessions(
        BrowserRuntime runtime,
        WayhunterSharedDbContext db,
        LoginAccountLookupService lookup,
        LoginCredentialValidationService credentials,
        VerifiedSessionCreationService sessions,
        IAuthenticatedSessionReader reader,
        ITrustedAdministratorRoleReader roles,
        TimeProvider clock,
        IConfiguration configuration,
        AdminBrowserCatalog catalog)
    {
        public Task<AuthorizedSessionIdentity?> AuthorizeAsync(string? token, CancellationToken ct) =>
            new AuthenticatedSessionAuthorizationService(runtime.Tokens, reader, clock).AuthorizeAsync(token, ct);

        public async Task<(AdminBrowserSession Session, string Token)?> CreateAsync(
            string email, string password, CancellationToken ct)
        {
            var account = await lookup.FindByEmailAsync(email, ct);
            if (!credentials.Validate(account, password) || account is null ||
                account.DeletionRequestedAtUtc.HasValue || !await IsAdminAsync(account.UserId, ct))
                return null;

            var permissions = await PermissionsAsync(account.UserId, ct);
            var now = clock.GetUtcNow();
            var session = sessions.Create(account, now, now.AddHours(1));
            var token = runtime.Tokens.Issue(account, session, now);
            db.IdentitySessions.Add(session);
            await db.SaveChangesAsync(ct);
            return (new AdminBrowserSession(account.UserId, session.ExpiresAtUtc, permissions), token);
        }

        public async Task<AdminBrowserSession?> ResolveAsync(AuthorizedSessionIdentity identity, CancellationToken ct)
        {
            if (!await IsAdminAsync(identity.UserId, ct))
                return null;

            var session = await reader.FindSessionAsync(identity.SessionId, ct);
            return session is not null && session.IsActiveAt(clock.GetUtcNow())
                ? new AdminBrowserSession(identity.UserId, session.ExpiresAtUtc, await PermissionsAsync(identity.UserId, ct))
                : null;
        }

        private Task<string[]> PermissionsAsync(string userId, CancellationToken ct) =>
            configuration.GetValue<bool>("AdminBrowserAuth:EnableCatalogReads") && db.Database.IsSqlServer()
                ? catalog.PermissionsAsync(userId, clock.GetUtcNow(), ct)
                : Task.FromResult(Array.Empty<string>());

        public async Task<bool> IsAdminAsync(string userId, CancellationToken ct)
        {
            var assignment = await roles.FindAssignmentAsync(userId, ct);
            return assignment is { Role: "Admin", Status: AdministratorRoleAssignmentStatus.Active } &&
                string.Equals(assignment.UserId, userId, StringComparison.Ordinal);
        }
    }
}
