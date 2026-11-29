BEGIN TRANSACTION;
CREATE TABLE [CampaignAdminAudits] (
    [Id] uniqueidentifier NOT NULL,
    [RecordId] uniqueidentifier NOT NULL,
    [Action] nvarchar(40) NOT NULL,
    [Actor] nvarchar(256) NOT NULL,
    [AtUtc] datetimeoffset NOT NULL,
    CONSTRAINT [PK_CampaignAdminAudits] PRIMARY KEY ([Id])
);

CREATE TABLE [CampaignSponsors] (
    [Id] uniqueidentifier NOT NULL,
    [Name] nvarchar(160) NOT NULL,
    CONSTRAINT [PK_CampaignSponsors] PRIMARY KEY ([Id])
);

CREATE TABLE [AdminCampaigns] (
    [Id] uniqueidentifier NOT NULL,
    [Type] int NOT NULL,
    [SponsorId] uniqueidentifier NOT NULL,
    [ContentId] uniqueidentifier NOT NULL,
    [TargetDistrict] nvarchar(160) NULL,
    [BudgetCoins] bigint NOT NULL,
    [StartAtUtc] datetimeoffset NOT NULL,
    [EndAtUtc] datetimeoffset NOT NULL,
    [Status] int NOT NULL,
    [RowVersion] rowversion NULL,
    CONSTRAINT [PK_AdminCampaigns] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_AdminCampaigns_CampaignSponsors_SponsorId] FOREIGN KEY ([SponsorId]) REFERENCES [CampaignSponsors] ([Id])
);

CREATE TABLE [CampaignContentAuthorizations] (
    [SponsorId] uniqueidentifier NOT NULL,
    [Type] int NOT NULL,
    [ContentId] uniqueidentifier NOT NULL,
    [Reason] nvarchar(1000) NOT NULL,
    [VerifiedBy] nvarchar(256) NOT NULL,
    [VerifiedAtUtc] datetimeoffset NOT NULL,
    CONSTRAINT [PK_CampaignContentAuthorizations] PRIMARY KEY ([SponsorId], [Type], [ContentId]),
    CONSTRAINT [FK_CampaignContentAuthorizations_CampaignSponsors_SponsorId] FOREIGN KEY ([SponsorId]) REFERENCES [CampaignSponsors] ([Id])
);

CREATE INDEX [IX_AdminCampaigns_SponsorId] ON [AdminCampaigns] ([SponsorId]);

CREATE INDEX [IX_CampaignAdminAudits_RecordId_AtUtc] ON [CampaignAdminAudits] ([RecordId], [AtUtc]);

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261129104035_Adm14CampaignAdminSchema', N'10.0.15');

COMMIT;
GO
