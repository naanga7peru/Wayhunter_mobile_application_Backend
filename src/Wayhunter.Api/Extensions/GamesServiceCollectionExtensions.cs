
using System;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Wayhunter.Api.BackgroundServices;
using Wayhunter.Api.Services.Games;
using Wayhunter.Api.Services.HunterPlaces;
using Wayhunter.Application.Modules.Games.Interfaces;
using Wayhunter.Application.Modules.Games.Services;
using Wayhunter.Infrastructure.Integrations.Games;
using Wayhunter.Infrastructure.Persistence.Repositories.Games;

namespace Wayhunter.Api.Extensions;

public static class GamesServiceCollectionExtensions
{
    private const string SqlPersistenceFlag =
        "Games:EnableSqlPersistence";
    private const string SqlAttemptWriterFlag =
        "Games:EnableSqlAttemptWriter";

    // Shared production gate for stage proof decisions and SQL registration.
    public static bool IsProductionStageProofReviewEnabled(
        IConfiguration configuration, IHostEnvironment? environment) =>
        environment?.IsProduction() == true &&
        configuration.GetValue<bool>(SqlPersistenceFlag) &&
        configuration.GetValue<bool>(SqlAttemptWriterFlag) &&
        configuration.GetValue<bool>("Games:EnableProductionAttemptWriter") &&
        configuration.GetValue<bool>("Games:EnableProductionProofSubmission") &&
        configuration.GetValue<bool>("Games:EnableAdminReviewReads") &&
        configuration.GetValue<bool>("Games:EnableProductionStageProofReview") &&
        configuration.GetValue<bool>("AdminBrowserAuth:EnableGameReviewWrites") &&
        configuration.GetValue<bool>("Identity:EnableSharedAuthentication");

    // Shared gate for MVC actions and dependency registration. Production is
    // fail-closed unless explicitly opted in with durable SQL and shared auth.
    public static bool IsCreatorPictureUploadEnabled(
        IConfiguration configuration, IHostEnvironment? environment) =>
        configuration.GetValue<bool>(SqlPersistenceFlag) &&
        configuration.GetValue<bool>("Games:EnableCreatorPictureUploads") &&
        (environment?.IsDevelopment() == true ||
            (environment?.IsProduction() == true &&
             configuration.GetValue<bool>("Games:EnableProductionCreatorPictureUploads") &&
             configuration.GetValue<bool>("Identity:EnableSharedAuthentication")));

    /// <summary>
    /// Registers the current M5 in-memory workflow store and
    /// the application services backed by its implemented contracts.
    /// SQL persistence remains limited to the CRUD contracts below.
    /// </summary>
    public static IServiceCollection AddGamesApplicationServices(
        this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Keep the prototype store isolated from scoped live SQL/Cloudinary
        // services. Its no-argument constructor fails closed for proof capture.
        services.TryAddSingleton<InMemoryGameSubmissionStore>(_ =>
            new InMemoryGameSubmissionStore());

        services.TryAddSingleton<IGameRepository>(sp =>
            sp.GetRequiredService<InMemoryGameSubmissionStore>());
        services.TryAddSingleton<IGameDraftCreateOperationStore>(sp =>
            sp.GetRequiredService<InMemoryGameSubmissionStore>());
        services.TryAddSingleton<IGameDraftDeletionRepository>(sp =>
            sp.GetRequiredService<InMemoryGameSubmissionStore>());
        services.TryAddSingleton<IGameSubmissionStore>(sp =>
            sp.GetRequiredService<InMemoryGameSubmissionStore>());
        services.TryAddSingleton<IGameApprovalStore>(sp =>
            sp.GetRequiredService<InMemoryGameSubmissionStore>());
        services.TryAddSingleton<IGameModerationStore>(sp =>
            sp.GetRequiredService<InMemoryGameSubmissionStore>());
        // The in-memory workflow remains available to unit tests and draft workflows,
        // but must never acknowledge a mobile attempt as durably created.
        services.TryAddSingleton<IStartGameAttemptStore, UnavailableGameAttemptStore>();
        services.TryAddSingleton<ISubmitGameStageProofStore>(sp =>
            sp.GetRequiredService<InMemoryGameSubmissionStore>());
        services.TryAddSingleton<IGameStageProofDecisionStore>(sp =>
            sp.GetRequiredService<InMemoryGameSubmissionStore>());
        services.TryAddSingleton<IGamePendingStageProofQueryStore>(sp =>
            sp.GetRequiredService<InMemoryGameSubmissionStore>());
        services.TryAddSingleton<IAvailableGamesQueryStore>(sp =>
            sp.GetRequiredService<InMemoryGameSubmissionStore>());
        services.TryAddSingleton<IMyGamesQueryStore>(sp =>
            sp.GetRequiredService<InMemoryGameSubmissionStore>());
        services.TryAddSingleton<ICurrentGameStageQueryStore, UnavailableGameAttemptStore>();
        services.TryAddSingleton<IExpiredGameArchiveStore>(sp =>
            sp.GetRequiredService<InMemoryGameSubmissionStore>());

        services.TryAddScoped<GameService>();
        services.TryAddScoped<GameDraftDeletionService>();
        services.TryAddScoped<GameSubmissionService>();
        services.TryAddScoped<GameApprovalService>();
        services.TryAddScoped<GameModerationService>();
        services.TryAddScoped<StartGameAttemptService>();
        services.TryAddScoped<GetPendingGameStageProofsService>();
        services.TryAddScoped<ArchiveExpiredGamesService>();
        services.TryAddScoped<GetMyGamesQueryService>();

        // Draft creation can proceed for text-only clues. Until
        // an approved private-media ownership provider exists,
        // media-bearing drafts are rejected by this fail-closed
        // default instead of trusting a client-supplied media ID.
        services.TryAddScoped<
            IGameClueMediaAccessVerifier,
            UnavailableGameClueMediaAccessVerifier>();
        services.TryAddScoped<GameClueMediaOwnershipService>();
        services.TryAddScoped<VerifiedGameDraftService>();

        return services;
    }

    // Register only the M5 SQL CRUD repository contracts.
    // Other Game workflows are not SQL-ready yet.
    public static IServiceCollection AddGamesSqlPersistence(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        // Reuse the existing shared SQL DbContext.
        // This validates the connection string but
        // does not connect to or migrate the database.
        services.AddWayhunterSharedPersistence(
            configuration);

        // One SQL repository instance per DI scope.
        services.TryAddScoped<SqlGameRepository>();

        // Switch only the repository contracts that
        // SqlGameRepository actually implements.
        services.RemoveAll<IGameRepository>();
        services.RemoveAll<IGameDraftDeletionRepository>();
        services.RemoveAll<IExpiredGameArchiveStore>();
        services.RemoveAll<IGameDraftCreateOperationStore>();
        services.RemoveAll<IGameApprovalStore>();
        services.RemoveAll<IGameModerationStore>();
        services.RemoveAll<IGameSubmissionStore>();

        services.AddScoped<IGameRepository>(
            sp => sp.GetRequiredService<SqlGameRepository>());

        services.AddScoped<IGameDraftDeletionRepository>(
            sp => sp.GetRequiredService<SqlGameRepository>());
        services.AddScoped<IExpiredGameArchiveStore>(
            sp => sp.GetRequiredService<SqlGameRepository>());
        services.AddScoped<IGameDraftCreateOperationStore>(
            sp => sp.GetRequiredService<SqlGameRepository>());
        services.TryAddScoped<SqlGameAdminReviewStore>();
        services.AddScoped<IGameApprovalStore>(sp =>
            sp.GetRequiredService<SqlGameAdminReviewStore>());
        services.AddScoped<IGameModerationStore>(sp =>
            sp.GetRequiredService<SqlGameAdminReviewStore>());
        services.AddScoped<IGameSubmissionStore, SqlGameSubmissionStore>();

        return services;
    }

    // SQL is disabled unless explicitly enabled.
    // Preserve existing API behavior by default.
    public static IServiceCollection AddConfiguredGamesPersistence(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment? environment = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var enableSql =
            configuration.GetValue<bool>(SqlPersistenceFlag);

        if (enableSql)
        {
            services.AddGamesSqlPersistence(configuration);

            // Explicitly opt in to durable, read-only Admin review in Production.
            // Never register attempt writers, proof upload or review decision stores here.
            if (environment?.IsProduction() == true &&
                configuration.GetValue<bool>("Games:EnableAdminReviewReads"))
            {
                services.RemoveAll<IGamePendingStageProofQueryStore>();
                services.AddScoped<IGamePendingStageProofQueryStore, SqlGamePendingStageProofQueryStore>();
                services.RemoveAll<IGamePendingCompletionQueryStore>();
                services.AddScoped<IGamePendingCompletionQueryStore, SqlGamePendingCompletionQueryStore>();
                services.AddHttpClient<CloudinaryGameProofCaptureVerifier>(client =>
                    client.Timeout = TimeSpan.FromMinutes(3));
            }

            if (IsCreatorPictureUploadEnabled(configuration, environment))
            {
                services.AddScoped<SqlGameCreatorPictureStore>();

                services.RemoveAll<IGameClueMediaAccessVerifier>();

                services.AddScoped<
                    IGameClueMediaAccessVerifier,
                    SqlGameCreatorPictureVerifier>();
                services.AddHttpClient<CloudinaryGameCreatorPictureProvider>(client => client.Timeout = TimeSpan.FromMinutes(3));
            }

            // Explicit production opt-in for durable game start and stage reads.
            if (environment?.IsProduction() == true &&
                configuration.GetValue<bool>(SqlAttemptWriterFlag) &&
                configuration.GetValue<bool>("Games:EnableProductionAttemptWriter") &&
                configuration.GetValue<bool>("Identity:EnableSharedAuthentication"))
            {
                services.TryAddScoped<SqlGameAttemptRepository>();

                services.RemoveAll<IStartGameAttemptStore>();
                services.AddScoped<IStartGameAttemptStore>(sp =>
                    sp.GetRequiredService<SqlGameAttemptRepository>());

                services.TryAddScoped<SqlGamesReadRepository>();

                services.RemoveAll<ICurrentGameStageQueryStore>();
                services.AddScoped<ICurrentGameStageQueryStore>(sp =>
                    sp.GetRequiredService<SqlGamesReadRepository>());

                services.AddHttpClient<CloudinaryGameProofCaptureVerifier>(client =>
                    client.Timeout = TimeSpan.FromMinutes(3));

                // Explicit production opt-in for trusted, durable proof submission.
                if (configuration.GetValue<bool>(
                        "Games:EnableProductionProofSubmission"))
                {
                    services.RemoveAll<IGameProofCaptureVerifier>();
                    services.AddScoped<IGameProofCaptureVerifier>(sp =>
                        sp.GetRequiredService<CloudinaryGameProofCaptureVerifier>());

                    services.RemoveAll<ISubmitGameStageProofStore>();
                    services.AddScoped<ISubmitGameStageProofStore,
                        SqlGameProofSubmissionRepository>();
                }
            }

            // Explicitly opt in to authenticated SQL stage proof decisions.
            if (IsProductionStageProofReviewEnabled(configuration, environment))
            {
                services.AddHttpContextAccessor();

                services.RemoveAll<IGameStageProofDecisionAuthorizer>();
                services.AddScoped<IGameStageProofDecisionAuthorizer,
                    CurrentAdminGameProofDecisionAuthorizer>();

                services.RemoveAll<IGameStageProofDecisionStore>();
                services.AddScoped<IGameStageProofDecisionStore,
                    SqlGameProofReviewRepository>();
            }

            // Development attempt writes retain the existing local opt-in.
            if (environment?.IsDevelopment() == true &&
                configuration.GetValue<bool>(SqlAttemptWriterFlag))
            {
                services.AddScoped<SqlGameAttemptRepository>();
                services.RemoveAll<IStartGameAttemptStore>();
                services.AddScoped<IStartGameAttemptStore>(sp =>
                    sp.GetRequiredService<SqlGameAttemptRepository>());
                services.TryAddScoped<SqlGamesReadRepository>();
                services.RemoveAll<ICurrentGameStageQueryStore>();
                services.AddScoped<ICurrentGameStageQueryStore>(sp =>
                    sp.GetRequiredService<SqlGamesReadRepository>());
                services.AddHttpContextAccessor();
                services.AddHttpClient<CloudinaryGameProofCaptureVerifier>(client =>
                    client.Timeout = TimeSpan.FromMinutes(3));
                services.RemoveAll<ISubmitGameStageProofStore>();
                services.AddScoped<ISubmitGameStageProofStore, SqlGameProofSubmissionRepository>();
                services.AddScoped<IGameProofCaptureVerifier>(sp =>
                    sp.GetRequiredService<CloudinaryGameProofCaptureVerifier>());
                services.AddScoped<IGamePendingStageProofQueryStore, SqlGamePendingStageProofQueryStore>();
                services.AddScoped<IGameStageProofDecisionAuthorizer, CurrentAdminGameProofDecisionAuthorizer>();
                services.AddScoped<IGameStageProofDecisionStore, SqlGameProofReviewRepository>();
                services.AddScoped<IGamePendingCompletionQueryStore, SqlGamePendingCompletionQueryStore>();
                services.AddScoped<IGameCompletionDecisionStore, SqlGameCompletionDecisionStore>();
            }

            if (configuration.GetValue<bool>(
                    "Games:EnableExpiryWorker"))
            {
                var intervalSeconds = Math.Clamp(
                    configuration.GetValue<int?>(
                        "Games:ExpiryWorkerIntervalSeconds") ?? 30,
                    5,
                    3600);
                var batchSize = Math.Clamp(
                    configuration.GetValue<int?>(
                        "Games:ExpiryArchiveBatchSize") ?? 100,
                    1,
                    1000);

                services.AddSingleton<IHostedService>(sp =>
                    new GameExpiryHostedService(
                        sp.GetRequiredService<IServiceScopeFactory>(),
                        sp.GetRequiredService<
                            Microsoft.Extensions.Logging.ILogger<GameExpiryHostedService>>(),
                        TimeSpan.FromSeconds(intervalSeconds),
                        batchSize));
            }
        }

        return services;
    }

    /// <summary>
    /// Registers only durable Games read providers. The in-memory application
    /// store is never selected for the mobile HTTP read routes.
    /// </summary>
    public static IServiceCollection AddGamesReadApiServices(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.RemoveAll<IAvailableGamesQueryStore>();
        services.RemoveAll<IPublicGameDetailsQueryStore>();
        services.RemoveAll<IMyGameAttemptsQueryStore>();
        services.RemoveAll<IMyGamesQueryStore>();

        if (configuration.GetValue<bool>(SqlPersistenceFlag))
        {
            services.TryAddScoped<SqlGamesReadRepository>();
            services.AddScoped<IAvailableGamesQueryStore>(sp =>
                sp.GetRequiredService<SqlGamesReadRepository>());
            services.AddScoped<IPublicGameDetailsQueryStore>(sp =>
                sp.GetRequiredService<SqlGamesReadRepository>());
            services.AddScoped<IMyGameAttemptsQueryStore>(sp =>
                sp.GetRequiredService<SqlGamesReadRepository>());
            services.AddScoped<IMyGamesQueryStore>(sp =>
                sp.GetRequiredService<SqlGamesReadRepository>());
        }
        else
        {
            services.TryAddSingleton<UnavailableGamesReadQueryStores>();
            services.AddSingleton<IAvailableGamesQueryStore>(sp =>
                sp.GetRequiredService<UnavailableGamesReadQueryStores>());
            services.AddSingleton<IPublicGameDetailsQueryStore>(sp =>
                sp.GetRequiredService<UnavailableGamesReadQueryStores>());
            services.AddSingleton<IMyGameAttemptsQueryStore>(sp =>
                sp.GetRequiredService<UnavailableGamesReadQueryStores>());
            services.AddSingleton<IMyGamesQueryStore>(sp =>
                sp.GetRequiredService<UnavailableGamesReadQueryStores>());
        }

        services.TryAddScoped<GetAvailableGamesQueryService>();
        services.TryAddScoped<GetPublicGameDetailsQueryService>();
        services.TryAddScoped<GetMyGameAttemptsQueryService>();
        return services;
    }
}
