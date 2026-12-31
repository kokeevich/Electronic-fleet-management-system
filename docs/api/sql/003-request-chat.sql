SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.RepairRequests','U') IS NULL
    THROW 50003, 'Apply 002-repair-requests.sql first.', 1;

IF OBJECT_ID('dbo.RepairRequestMessages','U') IS NULL
BEGIN
    CREATE TABLE dbo.RepairRequestMessages (
        MessageId int IDENTITY PRIMARY KEY,
        RequestId int NOT NULL REFERENCES dbo.RepairRequests(RequestId),
        SenderUserId int NOT NULL REFERENCES dbo.Users(UserId),
        ClientMessageId uniqueidentifier NOT NULL,
        Text nvarchar(2000) NOT NULL CHECK (LEN(Text)>0),
        CreatedAtUtc datetimeoffset(7) NOT NULL,
        UNIQUE(SenderUserId,ClientMessageId),
        UNIQUE(RequestId,MessageId)
    );
END;
IF OBJECT_ID('dbo.RepairRequestMessageReads','U') IS NULL
BEGIN
    CREATE TABLE dbo.RepairRequestMessageReads (
        RequestId int NOT NULL,
        UserId int NOT NULL REFERENCES dbo.Users(UserId),
        LastMessageId int NOT NULL,
        PRIMARY KEY(RequestId,UserId),
        FOREIGN KEY(RequestId,LastMessageId) REFERENCES dbo.RepairRequestMessages(RequestId,MessageId)
    );
END;
COMMIT;
