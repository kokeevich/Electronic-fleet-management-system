SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.Users', N'U') IS NULL
    THROW 50001, 'Install the fleet schema first.', 1;
IF COL_LENGTH('dbo.Users', 'IsBlocked') IS NULL
    ALTER TABLE dbo.Users ADD IsBlocked bit NOT NULL CONSTRAINT DF_Users_IsBlocked DEFAULT (0);
IF COL_LENGTH('dbo.Users', 'AccessVersion') IS NULL
    ALTER TABLE dbo.Users ADD AccessVersion rowversion;
COMMIT;
