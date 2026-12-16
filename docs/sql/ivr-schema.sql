IF OBJECT_ID(N'[__EFMigrationsHistory]') IS NULL
BEGIN
    CREATE TABLE [__EFMigrationsHistory] (
        [MigrationId] nvarchar(150) NOT NULL,
        [ProductVersion] nvarchar(32) NOT NULL,
        CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
    );
END;
GO

BEGIN TRANSACTION;
CREATE TABLE [Workflow] (
    [Id] int NOT NULL IDENTITY,
    [Name] nvarchar(200) NOT NULL,
    [Description] nvarchar(1000) NULL,
    [CreatedUtc] datetime2 NOT NULL,
    [UpdatedUtc] datetime2 NOT NULL,
    [IsDefault] bit NULL,
    CONSTRAINT [PK_Workflow] PRIMARY KEY ([Id])
);

CREATE TABLE [Call] (
    [Id] uniqueidentifier NOT NULL,
    [SipCallId] nvarchar(256) NOT NULL,
    [CallerNumber] nvarchar(64) NULL,
    [CalledNumber] nvarchar(64) NULL,
    [StartUtc] datetime2 NOT NULL,
    [AnswerUtc] datetime2 NULL,
    [EndUtc] datetime2 NULL,
    [DurationSeconds] int NULL,
    [Status] nvarchar(20) NULL,
    [EndReason] nvarchar(500) NULL,
    [WorkflowId] int NULL,
    [WorkflowVersion] int NULL,
    CONSTRAINT [PK_Call] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_Call_Workflow_WorkflowId] FOREIGN KEY ([WorkflowId]) REFERENCES [Workflow] ([Id])
);

CREATE TABLE [EntryPoint] (
    [CalledNumber] nvarchar(64) NOT NULL,
    [WorkflowId] int NOT NULL,
    CONSTRAINT [PK_EntryPoint] PRIMARY KEY ([CalledNumber]),
    CONSTRAINT [FK_EntryPoint_Workflow_WorkflowId] FOREIGN KEY ([WorkflowId]) REFERENCES [Workflow] ([Id]) ON DELETE CASCADE
);

CREATE TABLE [WorkflowDraft] (
    [WorkflowId] int NOT NULL,
    [DefinitionJson] nvarchar(max) NOT NULL,
    [UpdatedUtc] datetime2 NOT NULL,
    [UpdatedBy] nvarchar(200) NULL,
    CONSTRAINT [PK_WorkflowDraft] PRIMARY KEY ([WorkflowId]),
    CONSTRAINT [FK_WorkflowDraft_Workflow_WorkflowId] FOREIGN KEY ([WorkflowId]) REFERENCES [Workflow] ([Id]) ON DELETE CASCADE
);

CREATE TABLE [WorkflowVersion] (
    [Id] int NOT NULL IDENTITY,
    [WorkflowId] int NOT NULL,
    [VersionNumber] int NOT NULL,
    [DefinitionJson] nvarchar(max) NOT NULL,
    [PublishedUtc] datetime2 NOT NULL,
    [PublishedBy] nvarchar(200) NULL,
    [Note] nvarchar(500) NULL,
    CONSTRAINT [PK_WorkflowVersion] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_WorkflowVersion_Workflow_WorkflowId] FOREIGN KEY ([WorkflowId]) REFERENCES [Workflow] ([Id]) ON DELETE CASCADE
);

CREATE TABLE [CallEvent] (
    [Id] int NOT NULL IDENTITY,
    [CallId] uniqueidentifier NOT NULL,
    [TimeUtc] datetime2 NOT NULL,
    [StepId] nvarchar(100) NOT NULL,
    [StepType] nvarchar(50) NOT NULL,
    [Outcome] nvarchar(50) NULL,
    CONSTRAINT [PK_CallEvent] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_CallEvent_Call_CallId] FOREIGN KEY ([CallId]) REFERENCES [Call] ([Id]) ON DELETE CASCADE
);

CREATE TABLE [CallVariable] (
    [Id] int NOT NULL IDENTITY,
    [CallId] uniqueidentifier NOT NULL,
    [Name] nvarchar(100) NOT NULL,
    [Type] nvarchar(10) NOT NULL,
    [Value] nvarchar(max) NOT NULL,
    CONSTRAINT [PK_CallVariable] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_CallVariable_Call_CallId] FOREIGN KEY ([CallId]) REFERENCES [Call] ([Id]) ON DELETE CASCADE
);

CREATE INDEX [IX_Call_CallerNumber] ON [Call] ([CallerNumber]);

CREATE INDEX [IX_Call_StartUtc] ON [Call] ([StartUtc]);

CREATE INDEX [IX_Call_WorkflowId] ON [Call] ([WorkflowId]);

CREATE INDEX [IX_CallEvent_CallId] ON [CallEvent] ([CallId]);

CREATE INDEX [IX_CallVariable_CallId] ON [CallVariable] ([CallId]);

CREATE INDEX [IX_EntryPoint_WorkflowId] ON [EntryPoint] ([WorkflowId]);

CREATE UNIQUE INDEX [IX_Workflow_IsDefault] ON [Workflow] ([IsDefault]) WHERE [IsDefault] IS NOT NULL;

CREATE UNIQUE INDEX [IX_Workflow_Name] ON [Workflow] ([Name]);

CREATE UNIQUE INDEX [IX_WorkflowVersion_WorkflowId_VersionNumber] ON [WorkflowVersion] ([WorkflowId], [VersionNumber]);

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261209091847_InitialCreate', N'10.0.16');

COMMIT;
GO

