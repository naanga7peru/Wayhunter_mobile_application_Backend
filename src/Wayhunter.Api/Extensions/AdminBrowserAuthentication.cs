using System.ComponentModel.DataAnnotations;
using System.Data;
using Wayhunter.Api.Authorization;
using System.Security.Cryptography;
using System.Security.Claims;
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
using Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;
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
            (!app.Configuration.GetValue<bool>("AdminBrowserAuth:EnableCatalogReads") &&
             !app.Configuration.GetValue<bool>("AdminBrowserAuth:EnableVoucherWrites") &&
             !app.Configuration.GetValue<bool>("AdminBrowserAuth:EnableGameReviewWrites") &&
             !app.Configuration.GetValue<bool>("AdminBrowserAuth:EnableUserModerationWrites") &&
             !app.Configuration.GetValue<bool>("AdminBrowserAuth:EnableHazardModerationWrites") &&
             !app.Configuration.GetValue<bool>("AdminBrowserAuth:EnableHunterReviewWrites") &&
             !app.Configuration.GetValue<bool>("AdminBrowserAuth:EnableAdvertisementWrites")))
            return;

        app.Use(async (http, next) =>
        {
            var request = http.Request;
            var operation = http.GetEndpoint()?.Metadata.GetMetadata<AdminBrowserReadAttribute>();
            var write = http.GetEndpoint()?.Metadata.GetMetadata<AdminBrowserWriteAttribute>();
            var isWrite = write is not null &&
                (HttpMethods.IsPost(request.Method) ||
                 (write.Permission == "advertisements.status.write" &&
                  HttpMethods.IsPatch(request.Method)));
            var isRead = operation is not null && HttpMethods.IsGet(request.Method) &&
                app.Configuration.GetValue<bool>("AdminBrowserAuth:EnableCatalogReads");
            if ((!isRead && !isWrite) || request.Headers.ContainsKey("Authorization") ||
                !request.Cookies.TryGetValue(Cookie, out var token))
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

            var browserSessions = http.RequestServices.GetRequiredService<BrowserSessions>();
            var db = http.RequestServices.GetRequiredService<WayhunterSharedDbContext>();
            if (isWrite)
            {
                var gameReviewWrite = write!.Permission is "games.creation-queue.write" or
                    "games.stage-proofs.write" or "games.completions.write";
                var hazardWrite = write.Permission == "hazards.moderation.write";
                var hunterWrite = write.Permission == "hunter.verification.write";
                var advertisementWrite = write.Permission is
                    "advertisements.draft.create" or
                    "advertisements.status.write";

                var writesEnabled = advertisementWrite
                    ? app.Configuration.GetValue<bool>("AdminBrowserAuth:EnableAdvertisementWrites") &&
                      app.Environment.IsDevelopment() &&
                      app.Configuration.GetValue<bool>("Advertisements:EnableSqlPersistence")
                    : hazardWrite
                    ? app.Configuration.GetValue<bool>("AdminBrowserAuth:EnableHazardModerationWrites")
                    : hunterWrite
                    ? app.Configuration.GetValue<bool>("AdminBrowserAuth:EnableHunterReviewWrites")
                    : write.Permission == "users.moderation.write"
                    ? app.Configuration.GetValue<bool>("AdminBrowserAuth:EnableUserModerationWrites")
                    : gameReviewWrite
                    ? app.Configuration.GetValue<bool>("AdminBrowserAuth:EnableGameReviewWrites")
                    : app.Configuration.GetValue<bool>("AdminBrowserAuth:EnableVoucherWrites") &&
                        write.Permission == "redemptions.request.write";
                if (!writesEnabled)
                {
                    await Error(http, 503, "ADMIN_UNAVAILABLE", "The Admin action is unavailable.").ExecuteAsync(http);
                    return;
                }

                var antiforgery = http.RequestServices.GetRequiredService<IAntiforgery>();
                if (!request.Headers.TryGetValue(Csrf, out var csrfToken) || csrfToken.Count != 1 ||
                    !await antiforgery.IsRequestValidAsync(http))
                {
                    await Error(http, 403, "ADMIN_REQUEST_DENIED", "Request denied.").ExecuteAsync(http);
                    return;
                }

                var writeIdentity = await browserSessions.AuthorizeAsync(token, http.RequestAborted);
                if (writeIdentity is null)
                {
                    await Error(http, 401, "ADMIN_SESSION_REQUIRED", "Sign in to continue.").ExecuteAsync(http);
                    return;
                }
                if (!await browserSessions.IsAdminAsync(writeIdentity.UserId, http.RequestAborted))
                {
                    await Error(http, 403, "ADMIN_SESSION_DENIED", "Administrator access is unavailable.").ExecuteAsync(http);
                    return;
                }

                var writeDb = http.RequestServices.GetRequiredService<WayhunterSharedDbContext>();
                if (advertisementWrite)
                {
                    if (!writeDb.Database.IsSqlServer())
                    {
                        await Error(http, 503, "ADMIN_UNAVAILABLE",
                            "Advertisement service unavailable.").ExecuteAsync(http);
                        return;
                    }

                    var connection = writeDb.Database.GetDbConnection();

                    if (!string.Equals(connection.DataSource,
                            @"(localdb)\MSSQLLocalDB",
                            StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(connection.Database,
                            "Wayhunter_E2E_FlutterBackend",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        await Error(http, 503, "ADMIN_UNAVAILABLE",
                            "Advertisement service unavailable.").ExecuteAsync(http);
                        return;
                    }
                }

                var writeNow = DateTimeOffset.UtcNow;
                var resourceType = "module";
                var resourceId = Guid.Empty;

                if (hazardWrite)
                {
                    if (!Guid.TryParse(
                        request.RouteValues["hazardId"]?.ToString(),
                        out resourceId) || resourceId == Guid.Empty)
                    {
                        await Error(http, 403, "ADMIN_ACCESS_DENIED",
                            "Invalid hazard resource.").ExecuteAsync(http);
                        return;
                    }

                    resourceType = "hazard";
                }

                if (hunterWrite)
                {
                    if (!Guid.TryParse(request.RouteValues["submissionId"]?.ToString(), out resourceId) ||
                        resourceId == Guid.Empty)
                    {
                        await Error(http, 403, "ADMIN_ACCESS_DENIED", "Invalid Hunter submission resource.").ExecuteAsync(http);
                        return;
                    }
                    resourceType = "hunterSubmission";
                }

                var hasWriteGrant = await writeDb.Set<AdminBrowserReadGrant>().AnyAsync(x =>
                    x.UserId == writeIdentity.UserId && x.Permission == write!.Permission &&
                    x.ResourceType == resourceType && x.ResourceId == resourceId && x.GrantedAtUtc <= writeNow &&
                    x.RevokedAtUtc == null && (x.ExpiresAtUtc == null || x.ExpiresAtUtc > writeNow),
                    http.RequestAborted);
                if (!hasWriteGrant)
                {
                    await Error(http, 403, "ADMIN_ACCESS_DENIED", "This Admin action is not assigned to your account.").ExecuteAsync(http);
                    return;
                }

                http.User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, writeIdentity.UserId),
                    new Claim("sub", writeIdentity.UserId),
                    new Claim(ClaimTypes.Role, "Admin")
                ], "WayhunterAdminBrowser"));
                await next(http);
                return;
            }

            if (operation?.Operation == AdminBrowserRead.HazardPhoto)
            {
                var identity = await browserSessions.AuthorizeAsync(token, http.RequestAborted);
                if (identity is null)
                {
                    await Error(http, 401, "ADMIN_SESSION_REQUIRED", "Sign in to continue.").ExecuteAsync(http);
                    return;
                }
                if (!await browserSessions.IsAdminAsync(identity.UserId, http.RequestAborted) ||
                    !Guid.TryParse(request.RouteValues["hazardId"]?.ToString(), out var hazardId) || hazardId == Guid.Empty)
                {
                    await Error(http, 403, "ADMIN_ACCESS_DENIED", "Access denied.").ExecuteAsync(http);
                    return;
                }
                var now = DateTimeOffset.UtcNow;
                var allowed = await db.Set<AdminBrowserReadGrant>().AnyAsync(x =>
                    x.UserId == identity.UserId && x.Permission == "hazards.read" &&
                    x.ResourceType == "hazard" && x.ResourceId == hazardId && x.GrantedAtUtc <= now &&
                    x.RevokedAtUtc == null && (x.ExpiresAtUtc == null || x.ExpiresAtUtc > now), http.RequestAborted);
                if (!allowed)
                {
                    await Error(http, 403, "ADMIN_ACCESS_DENIED", "Access denied.").ExecuteAsync(http);
                    return;
                }
                http.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, identity.UserId), new Claim("sub", identity.UserId),
                 new Claim(ClaimTypes.Role, "Admin")], "WayhunterAdminBrowser"));
                await next(http);
                return;
            }

            if (operation?.Operation == AdminBrowserRead.GameCreatorPicture)
            {
                var pictureCt = http.RequestAborted;

                var identity = await browserSessions.AuthorizeAsync(token, pictureCt);

                if (identity is null)
                {
                    await Error(http, 401, "ADMIN_SESSION_REQUIRED",
                        "Sign in to continue.").ExecuteAsync(http);
                    return;
                }

                if (!await browserSessions.IsAdminAsync(identity.UserId, pictureCt) ||
                    !Guid.TryParse(request.RouteValues["gameId"]?.ToString(), out var gameId) ||
                    gameId == Guid.Empty)
                {
                    await Error(http, 403, "ADMIN_ACCESS_DENIED",
                        "Access denied.").ExecuteAsync(http);
                    return;
                }

                if (!db.Database.IsSqlServer())
                {
                    await Error(http, 503, "ADMIN_UNAVAILABLE",
                        "The Admin service is unavailable.").ExecuteAsync(http);
                    return;
                }

                var now = DateTimeOffset.UtcNow;

                var allowed = await db.Set<AdminBrowserReadGrant>()
                    .AsNoTracking()
                    .AnyAsync(x =>
                        x.UserId == identity.UserId &&
                        x.Permission == "games.creation-queue.read" &&
                        x.GrantedAtUtc <= now &&
                        x.RevokedAtUtc == null &&
                        (x.ExpiresAtUtc == null || x.ExpiresAtUtc > now) &&
                        (
                            (x.ResourceType == "game" && x.ResourceId == gameId) ||
                            (x.ResourceType == "module" && x.ResourceId == Guid.Empty)
                        ), pictureCt);

                if (!allowed)
                {
                    await Error(http, 403, "ADMIN_ACCESS_DENIED",
                        "Game picture access is not assigned to your account.")
                        .ExecuteAsync(http);
                    return;
                }

                http.User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, identity.UserId),
                    new Claim("sub", identity.UserId),
                    new Claim(ClaimTypes.Role, "Admin")
                ], "WayhunterAdminBrowser"));

                await next(http);
                return;
            }

            if (operation?.Operation == AdminBrowserRead.HunterEvidence)
            {
                var identity = await browserSessions.AuthorizeAsync(token, http.RequestAborted);
                if (identity is null)
                {
                    await Error(http, 401, "ADMIN_SESSION_REQUIRED", "Sign in to continue.").ExecuteAsync(http);
                    return;
                }
                if (!await browserSessions.IsAdminAsync(identity.UserId, http.RequestAborted) ||
                    !Guid.TryParse(request.RouteValues["submissionId"]?.ToString(), out var submissionId) || submissionId == Guid.Empty)
                {
                    await Error(http, 403, "ADMIN_ACCESS_DENIED", "Access denied.").ExecuteAsync(http);
                    return;
                }
                var now = DateTimeOffset.UtcNow;
                var allowed = await db.Set<AdminBrowserReadGrant>().AsNoTracking().AnyAsync(x =>
                    x.UserId == identity.UserId && x.Permission == "hunter.verification.read" &&
                    x.ResourceType == "hunterSubmission" && x.ResourceId == submissionId &&
                    x.GrantedAtUtc <= now && x.RevokedAtUtc == null &&
                    (x.ExpiresAtUtc == null || x.ExpiresAtUtc > now), http.RequestAborted);
                if (!allowed)
                {
                    await Error(http, 403, "ADMIN_ACCESS_DENIED", "Access denied.").ExecuteAsync(http);
                    return;
                }
                http.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, identity.UserId), new Claim("sub", identity.UserId),
                 new Claim(ClaimTypes.Role, "Admin")], "WayhunterAdminBrowser"));
                await next(http);
                return;
            }

            // Game review endpoints execute their MVC controller after this browser session
            // bridge has checked the active Admin role and exact module permission. They must
            // not be projected through the generic catalog reader.
            if (operation?.Operation is AdminBrowserRead.GameStageProofs or AdminBrowserRead.GameCompletions or AdminBrowserRead.GameLeaderboard or AdminBrowserRead.GameInventory)
            {
                var identity = await browserSessions.AuthorizeAsync(token, http.RequestAborted);
                if (identity is null)
                {
                    await Error(http, 401, "ADMIN_SESSION_REQUIRED", "Sign in to continue.").ExecuteAsync(http);
                    return;
                }
                if (!await browserSessions.IsAdminAsync(identity.UserId, http.RequestAborted))
                {
                    await Error(http, 403, "ADMIN_SESSION_DENIED", "Administrator access is unavailable.").ExecuteAsync(http);
                    return;
                }

                var requiredPermission = operation.Operation switch
                {
                    AdminBrowserRead.GameStageProofs => "games.stage-proofs.read",
                    AdminBrowserRead.GameCompletions => "games.completions.read",
                    AdminBrowserRead.GameLeaderboard => "games.leaderboard.read",
                    AdminBrowserRead.GameInventory => "games.inventory.read",
                    _ => throw new InvalidOperationException("Unsupported game read operation.")
                };
                var hasReadGrant = await db.Set<AdminBrowserReadGrant>().AnyAsync(x =>
                    x.UserId == identity.UserId && x.Permission == requiredPermission &&
                    x.ResourceType == "module" && x.ResourceId == Guid.Empty &&
                    x.GrantedAtUtc <= DateTimeOffset.UtcNow && x.RevokedAtUtc == null &&
                    (x.ExpiresAtUtc == null || x.ExpiresAtUtc > DateTimeOffset.UtcNow),
                    http.RequestAborted);
                if (!hasReadGrant)
                {
                    await Error(http, 403, "ADMIN_ACCESS_DENIED", "Game review access is not assigned to your account.").ExecuteAsync(http);
                    return;
                }

                http.User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, identity.UserId),
                    new Claim("sub", identity.UserId),
                    new Claim(ClaimTypes.Role, "Admin")
                ], "WayhunterAdminBrowser"));
                await next(http);
                return;
            }

            if (operation?.Operation is (AdminBrowserRead.DashboardRegistrations or AdminBrowserRead.DashboardPlannedTrips) &&
                (!app.Environment.IsDevelopment() || !db.Database.IsSqlServer() ||
                    !AdminBrowserCatalog.IsAllowedRegistrationDatabase(db.Database.GetConnectionString(),
                        app.Configuration["AdminBrowserAuth:DashboardAnalyticsLocalDbInstance"])))
            {
                await Error(http, 503, "ADMIN_UNAVAILABLE", "Registration analytics is unavailable.").ExecuteAsync(http);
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
                    var identity = await browserSessions.AuthorizeAsync(token, ct);
                    if (identity is null)
                        return Error(http, 401, "ADMIN_SESSION_REQUIRED", "Sign in to continue.");
                    if (!await browserSessions.IsAdminAsync(identity.UserId, ct))
                        return Error(http, 403, "ADMIN_SESSION_DENIED", "Administrator access is unavailable.");

                    var catalog = http.RequestServices.GetRequiredService<AdminBrowserCatalog>();
                    var clock = http.RequestServices.GetRequiredService<TimeProvider>();
                    var read = await catalog.ReadAsync(http, operation!.Operation, identity.UserId, clock.GetUtcNow(), ct);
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
        AdminBrowserCatalog catalog,
        Microsoft.Extensions.Hosting.IHostEnvironment hostEnvironment)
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

        private async Task<string[]> PermissionsAsync(string userId, CancellationToken ct)
        {
            var permissions = await ExistingPermissionsAsync(userId, ct);

            if (configuration.GetValue<bool>("AdminBrowserAuth:EnableAdvertisementWrites") &&
                configuration.GetValue<bool>("Advertisements:EnableSqlPersistence") &&
                db.Database.IsSqlServer())
            {
                var advertisementConnection = db.Database.GetDbConnection();

                if (string.Equals(advertisementConnection.DataSource,
                        @"(localdb)\MSSQLLocalDB",
                        StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(advertisementConnection.Database,
                        "Wayhunter_E2E_FlutterBackend",
                        StringComparison.OrdinalIgnoreCase))
                {
                    var advertisementNow = clock.GetUtcNow();

                    var advertisementPermissions = await db.Set<AdminBrowserReadGrant>()
                        .AsNoTracking()
                        .Where(x => x.UserId == userId &&
                            x.ResourceType == "module" &&
                            x.ResourceId == Guid.Empty &&
                            x.GrantedAtUtc <= advertisementNow &&
                            x.RevokedAtUtc == null &&
                            (x.ExpiresAtUtc == null || x.ExpiresAtUtc > advertisementNow) &&
                            (x.Permission == "advertisements.draft.create" ||
                             x.Permission == "advertisements.status.write"))
                        .Select(x => x.Permission)
                        .Distinct()
                        .ToArrayAsync(ct);

                    permissions = permissions.Concat(advertisementPermissions)
                        .Distinct(StringComparer.Ordinal).ToArray();
                }
            }

            if (!db.Database.IsSqlServer())
                return permissions;

            var connection = db.Database.GetDbConnection();

            var localDatabase =
                string.Equals(
                    connection.DataSource,
                    @"(localdb)\MSSQLLocalDB",
                    StringComparison.OrdinalIgnoreCase) &&
                string.Equals(
                    connection.Database,
                    "Wayhunter_E2E_FlutterBackend",
                    StringComparison.OrdinalIgnoreCase);

            var configuredDatabase = configuration[
                "AdminHunterProductionProvisioning:DatabaseName"];

            var configuredAdminId = configuration[
                "AdminHunterProductionProvisioning:AuthorizedAdminUserId"];

            var productionHunterEnabled =
                string.Equals(
                    hostEnvironment.EnvironmentName,
                    "Production",
                    StringComparison.OrdinalIgnoreCase) &&

                configuration.GetValue<bool>(
                    "AdminHunterProductionProvisioning:Enabled") &&

                configuration.GetValue<bool>(
                    "AdminHunterProductionProvisioning:EnableModerationWrites") &&

                !string.IsNullOrWhiteSpace(configuredDatabase) &&

                string.Equals(
                    connection.Database,
                    configuredDatabase,
                    StringComparison.OrdinalIgnoreCase) &&

                Guid.TryParseExact(
                    configuredAdminId,
                    "D",
                    out var authorizedAdminId) &&

                authorizedAdminId != Guid.Empty &&

                string.Equals(
                    userId,
                    authorizedAdminId.ToString("D"),
                    StringComparison.OrdinalIgnoreCase);

            var hazardEnabled =
                localDatabase &&
                configuration.GetValue<bool>(
                    "AdminBrowserAuth:EnableHazardModerationWrites");

            var hunterEnabled =
                (localDatabase || productionHunterEnabled) &&
                configuration.GetValue<bool>(
                    "AdminBrowserAuth:EnableHunterReviewWrites");

            if (!hazardEnabled && !hunterEnabled)
                return permissions;

            var now = clock.GetUtcNow();

            var resourceWrites = await db.Set<AdminBrowserReadGrant>()
                .AsNoTracking()
                .Where(x =>
                    x.UserId == userId &&
                    x.ResourceId != Guid.Empty &&
                    x.GrantedAtUtc <= now &&
                    x.RevokedAtUtc == null &&
                    (x.ExpiresAtUtc == null || x.ExpiresAtUtc > now) &&
                    (hazardEnabled && x.Permission == "hazards.moderation.write" && x.ResourceType == "hazard" ||
                     hunterEnabled && x.Permission == "hunter.verification.write" && x.ResourceType == "hunterSubmission"))
                .Select(x => x.Permission).Distinct().ToArrayAsync(ct);

            return permissions.Concat(resourceWrites).Distinct(StringComparer.Ordinal).ToArray();
        }

        private async Task<string[]> ExistingPermissionsAsync(string userId, CancellationToken ct)
        {
            var permissions = configuration.GetValue<bool>("AdminBrowserAuth:EnableCatalogReads") &&
                db.Database.IsSqlServer()
                ? await catalog.PermissionsAsync(userId, clock.GetUtcNow(), ct)
                : Array.Empty<string>();

            if (!configuration.GetValue<bool>("AdminBrowserAuth:EnableVoucherWrites") || !db.Database.IsSqlServer())
            {
                if (!configuration.GetValue<bool>("AdminBrowserAuth:EnableGameReviewWrites") &&
                    !configuration.GetValue<bool>("AdminBrowserAuth:EnableUserModerationWrites") || !db.Database.IsSqlServer())
                    return permissions;
                return await AppendBrowserWritesAsync(permissions, userId, ct);
            }

            var now = DateTimeOffset.UtcNow;
            var canWriteRedemptions = await db.Set<AdminBrowserReadGrant>().AnyAsync(x =>
                x.UserId == userId && x.Permission == "redemptions.request.write" &&
                x.ResourceType == "module" && x.ResourceId == Guid.Empty &&
                x.GrantedAtUtc <= now && x.RevokedAtUtc == null &&
                (x.ExpiresAtUtc == null || x.ExpiresAtUtc > now), ct);
            if (canWriteRedemptions)
                permissions = permissions.Append("redemptions.request.write").Distinct(StringComparer.Ordinal).ToArray();
            return configuration.GetValue<bool>("AdminBrowserAuth:EnableGameReviewWrites") ||
                configuration.GetValue<bool>("AdminBrowserAuth:EnableUserModerationWrites")
                ? await AppendBrowserWritesAsync(permissions, userId, ct) : permissions;
        }

        private async Task<string[]> AppendBrowserWritesAsync(string[] permissions, string userId, CancellationToken ct)
        {
            var now = clock.GetUtcNow();
            var gameWritesEnabled = configuration.GetValue<bool>("AdminBrowserAuth:EnableGameReviewWrites");
            var moderationWritesEnabled = configuration.GetValue<bool>("AdminBrowserAuth:EnableUserModerationWrites");
            var gamePermissions = await db.Set<AdminBrowserReadGrant>().AsNoTracking()
                .Where(x => x.UserId == userId && x.ResourceType == "module" && x.ResourceId == Guid.Empty &&
                    x.GrantedAtUtc <= now && x.RevokedAtUtc == null &&
                    (x.ExpiresAtUtc == null || x.ExpiresAtUtc > now) &&
                    ((gameWritesEnabled &&
                      (x.Permission == "games.creation-queue.write" || x.Permission == "games.stage-proofs.write" ||
                       x.Permission == "games.completions.write")) ||
                     (moderationWritesEnabled &&
                      x.Permission == "users.moderation.write")))
                .Select(x => x.Permission).ToArrayAsync(ct);
            return permissions.Concat(gamePermissions).Distinct(StringComparer.Ordinal).ToArray();
        }

        public async Task<bool> IsAdminAsync(string userId, CancellationToken ct)
        {
            var assignment = await roles.FindAssignmentAsync(userId, ct);
            return assignment is { Role: "Admin", Status: AdministratorRoleAssignmentStatus.Active } &&
                string.Equals(assignment.UserId, userId, StringComparison.Ordinal);
        }
    }
}
