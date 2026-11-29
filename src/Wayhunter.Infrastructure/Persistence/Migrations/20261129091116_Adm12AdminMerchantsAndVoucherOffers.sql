BEGIN TRANSACTION;
CREATE TABLE [AdminMerchants] (
    [Id] uniqueidentifier NOT NULL,
    [Name] nvarchar(160) NOT NULL,
    [CreatedByAdminUserId] nvarchar(256) NOT NULL,
    [CreatedAtUtc] datetimeoffset NOT NULL,
    [UpdatedByAdminUserId] nvarchar(256) NOT NULL,
    [UpdatedAtUtc] datetimeoffset NOT NULL,
    [VerifiedByAdminUserId] nvarchar(256) NULL,
    [VerifiedAtUtc] datetimeoffset NULL,
    [VerificationReason] nvarchar(1000) NULL,
    [RowVersion] rowversion NOT NULL,
    CONSTRAINT [PK_AdminMerchants] PRIMARY KEY ([Id])
);

CREATE TABLE [AdminMerchantVoucherOffers] (
    [OfferId] uniqueidentifier NOT NULL,
    [MerchantId] uniqueidentifier NOT NULL,
    [CreatedByAdminUserId] nvarchar(256) NOT NULL,
    [CreatedAtUtc] datetimeoffset NOT NULL,
    [VerifiedByAdminUserId] nvarchar(256) NULL,
    [VerifiedAtUtc] datetimeoffset NULL,
    [VerificationReason] nvarchar(1000) NULL,
    [RowVersion] rowversion NOT NULL,
    CONSTRAINT [PK_AdminMerchantVoucherOffers] PRIMARY KEY ([OfferId]),
    CONSTRAINT [FK_AdminMerchantVoucherOffers_AdminMerchants_MerchantId] FOREIGN KEY ([MerchantId]) REFERENCES [AdminMerchants] ([Id]),
    CONSTRAINT [FK_AdminMerchantVoucherOffers_SampleVoucherOffers_OfferId] FOREIGN KEY ([OfferId]) REFERENCES [SampleVoucherOffers] ([Id])
);

CREATE INDEX [IX_AdminMerchantVoucherOffers_MerchantId] ON [AdminMerchantVoucherOffers] ([MerchantId]);

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261129091116_Adm12AdminMerchantsAndVoucherOffers', N'10.0.15');

COMMIT;
GO

