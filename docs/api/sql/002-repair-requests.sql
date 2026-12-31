SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH('dbo.Users','AccessVersion') IS NULL
    THROW 50002, 'Apply 001-user-access.sql first.', 1;

IF OBJECT_ID('dbo.RepairRequests','U') IS NULL
BEGIN
    CREATE TABLE dbo.RepairRequests (
        RequestId int IDENTITY PRIMARY KEY,
        VehicleId int NOT NULL REFERENCES dbo.Vehicles(VehicleId),
        CreatedByUserId int NOT NULL REFERENCES dbo.Users(UserId),
        AssignedMechanicUserId int NULL REFERENCES dbo.Users(UserId),
        Title nvarchar(160) NOT NULL CHECK (LEN(Title)>0),
        Description nvarchar(4000) NOT NULL CHECK (LEN(Description)>0),
        Status varchar(16) NOT NULL CHECK (Status IN ('New','InProgress','Completed','Cancelled')),
        Priority varchar(12) NOT NULL CHECK (Priority IN ('Low','Normal','High','Urgent')),
        CreatedAtUtc datetimeoffset(7) NOT NULL,
        UpdatedAtUtc datetimeoffset(7) NOT NULL,
        ClosedAtUtc datetimeoffset(7) NULL,
        Version rowversion NOT NULL,
        CHECK ((Status IN ('Completed','Cancelled') AND ClosedAtUtc IS NOT NULL)
            OR (Status IN ('New','InProgress') AND ClosedAtUtc IS NULL)),
        CHECK (Status NOT IN ('InProgress','Completed') OR AssignedMechanicUserId IS NOT NULL)
    );
    CREATE INDEX IX_RequestCreator ON dbo.RepairRequests(CreatedByUserId,Status,RequestId);
    CREATE INDEX IX_RequestMechanic ON dbo.RepairRequests(AssignedMechanicUserId,Status,RequestId);
    CREATE INDEX IX_RequestVehicle ON dbo.RepairRequests(VehicleId,RequestId);
END;

IF OBJECT_ID('dbo.RepairRequestStatusHistory','U') IS NULL
BEGIN
    CREATE TABLE dbo.RepairRequestStatusHistory (
        HistoryId int IDENTITY PRIMARY KEY,
        RequestId int NOT NULL REFERENCES dbo.RepairRequests(RequestId),
        PreviousStatus varchar(16) NULL,
        NewStatus varchar(16) NOT NULL,
        ChangedByUserId int NOT NULL REFERENCES dbo.Users(UserId),
        ChangedAtUtc datetimeoffset(7) NOT NULL,
        CHECK ((PreviousStatus IS NULL AND NewStatus='New') OR
            (PreviousStatus IS NOT NULL AND (
                (PreviousStatus='New' AND NewStatus IN ('InProgress','Cancelled')) OR
                (PreviousStatus='InProgress' AND NewStatus IN ('Completed','Cancelled')))))
    );
    CREATE INDEX IX_RequestStatus ON dbo.RepairRequestStatusHistory(RequestId,HistoryId);
END;

IF OBJECT_ID('dbo.RepairRequestAssignments','U') IS NULL
BEGIN
    CREATE TABLE dbo.RepairRequestAssignments (
        AssignmentId int IDENTITY PRIMARY KEY,
        RequestId int NOT NULL REFERENCES dbo.RepairRequests(RequestId),
        PreviousMechanicId int NULL REFERENCES dbo.Users(UserId),
        MechanicId int NULL REFERENCES dbo.Users(UserId),
        ChangedByUserId int NOT NULL REFERENCES dbo.Users(UserId),
        ChangedAtUtc datetimeoffset(7) NOT NULL
    );
    CREATE INDEX IX_RequestAssignments ON dbo.RepairRequestAssignments(RequestId,AssignmentId);
END;
COMMIT;
