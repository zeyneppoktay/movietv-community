CREATE TABLE IF NOT EXISTS "__AiMigrationsHistory" (
    "MigrationId" TEXT NOT NULL CONSTRAINT "PK___AiMigrationsHistory" PRIMARY KEY,
    "ProductVersion" TEXT NOT NULL
);

BEGIN TRANSACTION;
CREATE TABLE "AiModelPrices" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_AiModelPrices" PRIMARY KEY AUTOINCREMENT,
    "ProviderId" TEXT NOT NULL,
    "Model" TEXT NOT NULL,
    "InputUsdPer1M" REAL NOT NULL,
    "OutputUsdPer1M" REAL NOT NULL,
    "EffectiveFromUtc" TEXT NOT NULL,
    "SourceUrl" TEXT NOT NULL,
    "VerifiedUtc" TEXT NOT NULL,
    CONSTRAINT "CK_AiModelPrices_NonNegative" CHECK (InputUsdPer1M >= 0 AND OutputUsdPer1M >= 0)
);

CREATE TABLE "AiProviderEvents" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_AiProviderEvents" PRIMARY KEY AUTOINCREMENT,
    "CreatedUtc" TEXT NOT NULL,
    "Kind" TEXT NOT NULL,
    "ProviderId" TEXT NULL,
    "Model" TEXT NULL,
    "Detail" TEXT NULL,
    "ActorUserId" TEXT NULL
);

CREATE TABLE "AiProviderSettings" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_AiProviderSettings" PRIMARY KEY AUTOINCREMENT,
    "ProviderId" TEXT NOT NULL,
    "Enabled" INTEGER NULL,
    "Priority" INTEGER NULL,
    "Models" TEXT NULL,
    "UpdatedUtc" TEXT NOT NULL,
    "UpdatedBy" TEXT NULL
);

CREATE TABLE "AiUsageRecords" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_AiUsageRecords" PRIMARY KEY AUTOINCREMENT,
    "RequestId" TEXT NOT NULL,
    "Attempt" INTEGER NOT NULL,
    "CreatedUtc" TEXT NOT NULL,
    "Gateway" TEXT NOT NULL,
    "UpstreamHost" TEXT NULL,
    "Model" TEXT NOT NULL,
    "CapacityGroup" TEXT NULL,
    "Independence" TEXT NOT NULL,
    "Capability" TEXT NOT NULL,
    "DataClass" TEXT NOT NULL,
    "Outcome" TEXT NOT NULL,
    "HttpStatus" INTEGER NULL,
    "InputTokens" INTEGER NOT NULL,
    "OutputTokens" INTEGER NOT NULL,
    "TokensEstimated" INTEGER NOT NULL,
    "LatencyMs" INTEGER NOT NULL,
    "ServedFromCache" INTEGER NOT NULL,
    "SelectionReason" TEXT NULL,
    "FallbackReason" TEXT NULL,
    "ErrorCode" TEXT NULL,
    "QuotaState" TEXT NULL,
    "BilledUsd" REAL NULL,
    CONSTRAINT "CK_AiUsageRecords_Counts" CHECK (InputTokens >= 0 AND OutputTokens >= 0 AND Attempt >= 1 AND LatencyMs >= 0)
);

CREATE UNIQUE INDEX "IX_AiModelPrices_ProviderId_Model_EffectiveFromUtc" ON "AiModelPrices" ("ProviderId", "Model", "EffectiveFromUtc");

CREATE INDEX "IX_AiProviderEvents_CreatedUtc" ON "AiProviderEvents" ("CreatedUtc");

CREATE INDEX "IX_AiProviderEvents_ProviderId_CreatedUtc" ON "AiProviderEvents" ("ProviderId", "CreatedUtc");

CREATE UNIQUE INDEX "IX_AiProviderSettings_ProviderId" ON "AiProviderSettings" ("ProviderId");

CREATE INDEX "IX_AiUsageRecords_CreatedUtc" ON "AiUsageRecords" ("CreatedUtc");

CREATE INDEX "IX_AiUsageRecords_Gateway_CreatedUtc" ON "AiUsageRecords" ("Gateway", "CreatedUtc");

CREATE INDEX "IX_AiUsageRecords_RequestId" ON "AiUsageRecords" ("RequestId");

INSERT INTO "__AiMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261129111612_AddAiRouting', '10.0.15');

COMMIT;

