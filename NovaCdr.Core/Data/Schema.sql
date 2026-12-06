-- Safe to run repeatedly.
IF OBJECT_ID(N'dbo.ImportFile', N'U') IS NULL
CREATE TABLE dbo.ImportFile
(
    Id          INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ImportFile PRIMARY KEY,
    Name        NVARCHAR(260) NOT NULL,
    ImportedUtc DATETIME2(0)  NOT NULL CONSTRAINT DF_ImportFile_ImportedUtc DEFAULT SYSUTCDATETIME(),
    Inserted    INT           NOT NULL,
    Duplicates  INT           NOT NULL
);

IF OBJECT_ID(N'dbo.[Call]', N'U') IS NULL
CREATE TABLE dbo.[Call]
(
    Id                 BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Call PRIMARY KEY,
    ImportFileId       INT           NOT NULL CONSTRAINT FK_Call_ImportFile REFERENCES dbo.ImportFile (Id),
    ClusterId          NVARCHAR(64)  NOT NULL,
    Pkid               NVARCHAR(64)  NOT NULL,
    CallManagerId      INT           NOT NULL,
    CallId             BIGINT        NOT NULL,
    OriginationUtc     DATETIME2(0)  NOT NULL,
    ConnectUtc         DATETIME2(0)  NULL,
    DisconnectUtc      DATETIME2(0)  NOT NULL,
    DurationSeconds    INT           NOT NULL,
    Calling            NVARCHAR(64)  NOT NULL,
    OriginalCalled     NVARCHAR(64)  NOT NULL,
    FinalCalled        NVARCHAR(64)  NOT NULL,
    LastRedirect       NVARCHAR(64)  NOT NULL,
    CallingUser        NVARCHAR(128) NOT NULL,
    CalledUser         NVARCHAR(128) NOT NULL,
    OrigDevice         NVARCHAR(129) NOT NULL,
    DestDevice         NVARCHAR(129) NOT NULL,
    OrigCause          INT           NOT NULL,
    DestCause          INT           NOT NULL,
    LastRedirectReason INT           NOT NULL,
    HuntPilot          NVARCHAR(64)  NOT NULL
);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Call_Cluster_Pkid' AND object_id = OBJECT_ID(N'dbo.[Call]'))
    CREATE UNIQUE INDEX UX_Call_Cluster_Pkid ON dbo.[Call] (ClusterId, Pkid);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Call_Origination' AND object_id = OBJECT_ID(N'dbo.[Call]'))
    CREATE INDEX IX_Call_Origination ON dbo.[Call] (OriginationUtc);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Call_Calling' AND object_id = OBJECT_ID(N'dbo.[Call]'))
    CREATE INDEX IX_Call_Calling ON dbo.[Call] (Calling, OriginationUtc);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Call_OriginalCalled' AND object_id = OBJECT_ID(N'dbo.[Call]'))
    CREATE INDEX IX_Call_OriginalCalled ON dbo.[Call] (OriginalCalled, OriginationUtc);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Call_FinalCalled' AND object_id = OBJECT_ID(N'dbo.[Call]'))
    CREATE INDEX IX_Call_FinalCalled ON dbo.[Call] (FinalCalled, OriginationUtc);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Call_LastRedirect' AND object_id = OBJECT_ID(N'dbo.[Call]'))
    CREATE INDEX IX_Call_LastRedirect ON dbo.[Call] (LastRedirect, OriginationUtc);

IF OBJECT_ID(N'dbo.Extension', N'U') IS NULL
CREATE TABLE dbo.Extension
(
    Dn          NVARCHAR(64)  NOT NULL CONSTRAINT PK_Extension PRIMARY KEY,
    Name        NVARCHAR(200) NOT NULL CONSTRAINT DF_Extension_Name DEFAULT N'',
    Department  NVARCHAR(100) NOT NULL CONSTRAINT DF_Extension_Department DEFAULT N'',
    Kind        NVARCHAR(16)  NOT NULL CONSTRAINT DF_Extension_Kind DEFAULT N'other',
    Label       NVARCHAR(200) NOT NULL CONSTRAINT DF_Extension_Label DEFAULT N'',
    Destination NVARCHAR(64)  NOT NULL CONSTRAINT DF_Extension_Destination DEFAULT N'',
    Source      TINYINT       NOT NULL,
    UpdatedUtc  DATETIME2(0)  NOT NULL CONSTRAINT DF_Extension_UpdatedUtc DEFAULT SYSUTCDATETIME()
);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Extension_Department' AND object_id = OBJECT_ID(N'dbo.Extension'))
    CREATE INDEX IX_Extension_Department ON dbo.Extension (Department);
