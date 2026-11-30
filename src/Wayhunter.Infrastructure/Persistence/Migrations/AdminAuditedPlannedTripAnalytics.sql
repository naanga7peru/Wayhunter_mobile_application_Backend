:ON ERROR EXIT
-- Deploy with sqlcmd -b -I -v ExpectedInstance=<verified private LocalDB pipe instance>.
SET XACT_ABORT ON;
IF ISNULL(CONVERT(int, SERVERPROPERTY('IsLocalDB')), 0) <> 1
   OR ISNULL(CONVERT(nvarchar(128), SERVERPROPERTY('InstanceName')), N'') <> N'$(ExpectedInstance)'
   OR DB_NAME() COLLATE Latin1_General_100_BIN2 <> N'Wayhunter_Test_AdminBrowserCatalog_Admin7'
    THROW 51100, 'Wrong development analytics SQL target.', 1;
IF OBJECT_ID(N'dbo.AdminTripReadAudit', N'U') IS NULL
   OR DATABASE_PRINCIPAL_ID(N'WayhunterAdminTripReadRuntime') IS NULL
    THROW 51101, 'Existing audited trip boundary is required.', 1;
BEGIN TRANSACTION;
GO
CREATE OR ALTER PROCEDURE dbo.ReadScopedAdminPlannedTripCounts
    @Actor uniqueidentifier,
    @Days int,
    @Upcoming bit
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    IF @@TRANCOUNT = 0 OR @Actor IS NULL OR @Days IS NULL
       OR @Days NOT IN (7, 30, 90) OR @Upcoming IS NULL
        THROW 51102, 'Invalid audited aggregate context.', 1;

    DECLARE @now datetimeoffset = SYSUTCDATETIME() AT TIME ZONE 'UTC';
    DECLARE @today date = CONVERT(date, @now);
    DECLARE @start date = CASE WHEN @Upcoming = 1 THEN @today ELSE DATEADD(day, -@Days, @today) END;
    DECLARE @end date = DATEADD(day, @Days, @start);
    DECLARE @allowed TABLE (Id uniqueidentifier PRIMARY KEY);
    INSERT @allowed (Id)
    SELECT ResourceId
    FROM dbo.AdminBrowserReadGrants WITH (HOLDLOCK)
    WHERE UserId = LOWER(CONVERT(nvarchar(36), @Actor))
      AND Permission = 'trips.directory.read' AND ResourceType = 'trip'
      AND ResourceId <> '00000000-0000-0000-0000-000000000000'
      AND GrantedAtUtc <= @now AND RevokedAtUtc IS NULL
      AND (ExpiresAtUtc IS NULL OR ExpiresAtUtc > @now);

    IF NOT EXISTS (SELECT 1 FROM @allowed)
    BEGIN
        SELECT 403 AS StatusCode, CAST(NULL AS date) AS WindowStart;
        RETURN;
    END;

    DECLARE @counted TABLE (Id uniqueidentifier PRIMARY KEY, StartDate date NOT NULL);
    INSERT @counted (Id, StartDate)
    SELECT t.Id, t.StartDate
    FROM dbo.Trips AS t WITH (HOLDLOCK)
    INNER JOIN @allowed AS a ON a.Id = t.Id
    WHERE t.DraftStatus = 0 AND t.StartDate >= @start AND t.StartDate < @end;

    -- Preserve the existing obligation and action vocabulary, once per source trip.
    INSERT dbo.AdminTripReadAudit (ActorId, TripPlanId, ActionName)
    SELECT @Actor, Id, 'ListTrips' FROM @counted;

    SELECT 200 AS StatusCode, @start AS WindowStart;
    SELECT StartDate, COUNT_BIG(*) AS TripCount FROM @counted GROUP BY StartDate ORDER BY StartDate;
END;
GO
GRANT EXECUTE ON dbo.ReadScopedAdminPlannedTripCounts TO WayhunterAdminTripReadRuntime;
COMMIT TRANSACTION;
GO
