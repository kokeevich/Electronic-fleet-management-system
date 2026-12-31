SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.DirectMessages','U') IS NULL
BEGIN
    CREATE TABLE dbo.DirectMessages (
        MessageId int IDENTITY PRIMARY KEY,
        SenderUserId int NOT NULL REFERENCES dbo.Users(UserId),
        RecipientUserId int NOT NULL REFERENCES dbo.Users(UserId),
        ClientMessageId uniqueidentifier NOT NULL,
        Text nvarchar(2000) NOT NULL CHECK (LEN(Text)>0),
        CreatedAtUtc datetimeoffset(7) NOT NULL,
        ReadAtUtc datetimeoffset(7) NULL,
        CHECK(SenderUserId<>RecipientUserId),
        UNIQUE(SenderUserId,ClientMessageId)
    );
    CREATE INDEX IX_DirectPair ON dbo.DirectMessages(SenderUserId,RecipientUserId,MessageId);
    CREATE INDEX IX_DirectUnread ON dbo.DirectMessages(RecipientUserId,SenderUserId) WHERE ReadAtUtc IS NULL;
END;
COMMIT;
