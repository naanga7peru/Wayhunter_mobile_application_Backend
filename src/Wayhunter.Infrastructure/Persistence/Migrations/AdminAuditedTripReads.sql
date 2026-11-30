-- Apply with sqlcmd -b -I after the AdminBrowserReadGrants migration.
-- This script installs only the audited Admin trip read boundary.
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.AdminBrowserReadGrants', N'U') IS NULL
    THROW 51050, 'Admin browser grant schema is required.', 1;
BEGIN TRANSACTION;
IF DATABASE_PRINCIPAL_ID(N'WayhunterAdminTripReadRuntime') IS NULL
    CREATE ROLE WayhunterAdminTripReadRuntime AUTHORIZATION dbo;
IF OBJECT_ID(N'dbo.AdminTripReadAudit', N'U') IS NULL
    CREATE TABLE dbo.AdminTripReadAudit (
        AuditId bigint IDENTITY PRIMARY KEY,
        ActorId uniqueidentifier NOT NULL,
        TripPlanId uniqueidentifier NOT NULL,
        ActionName varchar(16) NOT NULL CHECK (ActionName IN ('ListTrips','ReadTrip')),
        RecordedAtUtc datetime2(7) NOT NULL DEFAULT SYSUTCDATETIME()
    );
IF OBJECT_ID(N'dbo.AdminSafetyReadAudit', N'U') IS NULL
    CREATE TABLE dbo.AdminSafetyReadAudit (
        AuditId bigint IDENTITY PRIMARY KEY,
        ActorId uniqueidentifier NOT NULL,
        TripPlanId uniqueidentifier NOT NULL,
        SessionId uniqueidentifier NOT NULL,
        ActionName varchar(32) NOT NULL CHECK (ActionName IN ('ListTripSafety','ReadTripSafety')),
        Outcome varchar(16) NOT NULL CHECK (Outcome = 'Success'),
        RecordedAtUtc datetime2(7) NOT NULL DEFAULT SYSUTCDATETIME()
    );
GO

CREATE OR ALTER PROCEDURE dbo.ReadScopedAdminTrips
    @Actor uniqueidentifier, @TripId uniqueidentifier = NULL, @Page int = 1, @PageSize int = 20
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    IF @@TRANCOUNT = 0 OR @Page < 1 OR @PageSize NOT BETWEEN 1 AND 100
        THROW 51051, 'Invalid audited read context.', 1;
    DECLARE @subject nvarchar(36) = LOWER(CONVERT(nvarchar(36), @Actor));
    DECLARE @now datetimeoffset = SYSUTCDATETIME() AT TIME ZONE 'UTC';
    DECLARE @allowed TABLE (Id uniqueidentifier PRIMARY KEY);
    INSERT @allowed
    SELECT ResourceId FROM dbo.AdminBrowserReadGrants WITH (HOLDLOCK)
    WHERE UserId=@subject AND Permission='trips.directory.read' AND ResourceType='trip'
      AND ResourceId<>'00000000-0000-0000-0000-000000000000' AND GrantedAtUtc<=@now
      AND RevokedAtUtc IS NULL AND (ExpiresAtUtc IS NULL OR ExpiresAtUtc>@now);
    IF NOT EXISTS (SELECT 1 FROM @allowed) BEGIN SELECT 403 AS StatusCode; RETURN; END;
    IF @TripId IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM dbo.Trips t INNER JOIN @allowed a ON a.Id=t.Id WHERE t.Id=@TripId)
        BEGIN SELECT 404 AS StatusCode; RETURN; END;
    DECLARE @skip bigint = (CONVERT(bigint,@Page)-1)*@PageSize;
    DECLARE @total int = (SELECT COUNT(*) FROM dbo.Trips t JOIN @allowed a ON a.Id=t.Id
        WHERE @TripId IS NULL OR t.Id=@TripId);
    DECLARE @rows TABLE (TripId uniqueidentifier PRIMARY KEY, DraftStatus int, StartDate date, EndDate date, PlannedStopCount int);
    INSERT @rows
    SELECT t.Id, t.DraftStatus, t.StartDate, t.EndDate,
           (SELECT COUNT(*) FROM dbo.TripStops s WHERE s.TripPlanId=t.Id)
    FROM dbo.Trips t JOIN @allowed a ON a.Id=t.Id
    WHERE @TripId IS NULL OR t.Id=@TripId
    ORDER BY t.StartDate DESC,t.Id OFFSET @skip ROWS FETCH NEXT @PageSize ROWS ONLY;
    INSERT dbo.AdminTripReadAudit (ActorId, TripPlanId, ActionName)
    SELECT @Actor, TripId, CASE WHEN @TripId IS NULL THEN 'ListTrips' ELSE 'ReadTrip' END FROM @rows;
    SELECT 200 AS StatusCode, @total AS TotalCount, CONVERT(bit,CASE WHEN @total>@skip+@PageSize THEN 1 ELSE 0 END) AS HasNext;
    SELECT TripId,DraftStatus,StartDate,EndDate,PlannedStopCount FROM @rows ORDER BY StartDate DESC,TripId;
END;
GO

CREATE OR ALTER PROCEDURE dbo.ReadScopedAdminSafetySessions
    @Actor uniqueidentifier, @TripId uniqueidentifier = NULL, @SessionId uniqueidentifier = NULL,
    @Page int = 1, @PageSize int = 20
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    IF @@TRANCOUNT = 0 OR @Page < 1 OR @PageSize NOT BETWEEN 1 AND 100
       OR (@TripId IS NULL AND @SessionId IS NOT NULL) OR (@TripId IS NOT NULL AND @SessionId IS NULL)
        THROW 51051, 'Invalid audited read context.', 1;
    DECLARE @subject nvarchar(36) = LOWER(CONVERT(nvarchar(36), @Actor));
    DECLARE @now datetimeoffset = SYSUTCDATETIME() AT TIME ZONE 'UTC';
    DECLARE @grants TABLE (ResourceType varchar(48), ResourceId uniqueidentifier, PRIMARY KEY (ResourceType,ResourceId));
    INSERT @grants
    SELECT ResourceType,ResourceId FROM dbo.AdminBrowserReadGrants WITH (HOLDLOCK)
    WHERE UserId=@subject AND Permission='group-trips.safety.read' AND ResourceType IN ('trip','tripSession')
      AND ResourceId<>'00000000-0000-0000-0000-000000000000' AND GrantedAtUtc<=@now
      AND RevokedAtUtc IS NULL AND (ExpiresAtUtc IS NULL OR ExpiresAtUtc>@now);
    IF NOT EXISTS (SELECT 1 FROM @grants WHERE ResourceType='trip')
       OR NOT EXISTS (SELECT 1 FROM @grants WHERE ResourceType='tripSession')
        BEGIN SELECT 403 AS StatusCode; RETURN; END;
    DECLARE @allowed TABLE (SessionId uniqueidentifier PRIMARY KEY, TripId uniqueidentifier);
    INSERT @allowed
    SELECT s.SessionId,s.TripPlanId FROM dbo.TripSafety_LiveTripSessions s
    JOIN @grants t ON t.ResourceType='trip' AND t.ResourceId=s.TripPlanId
    JOIN @grants r ON r.ResourceType='tripSession' AND r.ResourceId=s.SessionId
    WHERE @SessionId IS NULL OR (s.SessionId=@SessionId AND s.TripPlanId=@TripId);
    IF @SessionId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM @allowed)
        BEGIN SELECT 404 AS StatusCode; RETURN; END;
    DECLARE @skip bigint = (CONVERT(bigint,@Page)-1)*@PageSize;
    DECLARE @total int = (SELECT COUNT(*) FROM @allowed);
    DECLARE @rows TABLE (TripPlanId uniqueidentifier, SessionId uniqueidentifier PRIMARY KEY,
        TripStatus int, SessionStatus int, StartedAtUtc datetimeoffset, FinishedAtUtc datetimeoffset NULL,
        ActiveParticipantCount int);
    INSERT @rows
    SELECT t.Id,s.SessionId,t.DraftStatus,s.Status,s.StartedAtUtc,s.FinishedAtUtc,
           (SELECT COUNT(*) FROM dbo.TripSafety_TripMembers m WHERE m.TripPlanId=t.Id AND m.IsActive=1)
    FROM @allowed a JOIN dbo.TripSafety_LiveTripSessions s ON s.SessionId=a.SessionId
    JOIN dbo.Trips t ON t.Id=a.TripId
    ORDER BY s.StartedAtUtc DESC,s.SessionId OFFSET @skip ROWS FETCH NEXT @PageSize ROWS ONLY;
    INSERT dbo.AdminSafetyReadAudit (ActorId,TripPlanId,SessionId,ActionName,Outcome)
    SELECT @Actor,TripPlanId,SessionId,CASE WHEN @SessionId IS NULL THEN 'ListTripSafety' ELSE 'ReadTripSafety' END,'Success'
    FROM @rows;
    SELECT 200 AS StatusCode, @total AS TotalCount, CONVERT(bit,CASE WHEN @total>@skip+@PageSize THEN 1 ELSE 0 END) AS HasNext;
    SELECT TripPlanId,SessionId,TripStatus,SessionStatus,StartedAtUtc,FinishedAtUtc,ActiveParticipantCount
    FROM @rows ORDER BY StartedAtUtc DESC,SessionId;
END;
GO

DENY SELECT, INSERT, UPDATE, DELETE ON dbo.AdminTripReadAudit TO WayhunterAdminTripReadRuntime;
DENY SELECT, INSERT, UPDATE, DELETE ON dbo.AdminSafetyReadAudit TO WayhunterAdminTripReadRuntime;
GRANT EXECUTE ON dbo.ReadScopedAdminTrips TO WayhunterAdminTripReadRuntime;
GRANT EXECUTE ON dbo.ReadScopedAdminSafetySessions TO WayhunterAdminTripReadRuntime;
COMMIT TRANSACTION;
GO

