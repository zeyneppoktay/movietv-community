CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
    "MigrationId" TEXT NOT NULL CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY,
    "ProductVersion" TEXT NOT NULL
);

BEGIN TRANSACTION;
CREATE TABLE "AspNetRoles" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_AspNetRoles" PRIMARY KEY,
    "Name" TEXT NULL,
    "NormalizedName" TEXT NULL,
    "ConcurrencyStamp" TEXT NULL
);

CREATE TABLE "AspNetUsers" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_AspNetUsers" PRIMARY KEY,
    "DisplayName" TEXT NOT NULL,
    "Bio" TEXT NULL,
    "CreatedUtc" TEXT NOT NULL,
    "IsSample" INTEGER NOT NULL,
    "UserName" TEXT NULL,
    "NormalizedUserName" TEXT NULL,
    "Email" TEXT NULL,
    "NormalizedEmail" TEXT NULL,
    "EmailConfirmed" INTEGER NOT NULL,
    "PasswordHash" TEXT NULL,
    "SecurityStamp" TEXT NULL,
    "ConcurrencyStamp" TEXT NULL,
    "PhoneNumber" TEXT NULL,
    "PhoneNumberConfirmed" INTEGER NOT NULL,
    "TwoFactorEnabled" INTEGER NOT NULL,
    "LockoutEnd" TEXT NULL,
    "LockoutEnabled" INTEGER NOT NULL,
    "AccessFailedCount" INTEGER NOT NULL
);

CREATE TABLE "TmdbCache" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_TmdbCache" PRIMARY KEY AUTOINCREMENT,
    "Key" TEXT NOT NULL,
    "Json" TEXT NOT NULL,
    "ExpiresUtc" TEXT NOT NULL
);

CREATE TABLE "AspNetRoleClaims" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_AspNetRoleClaims" PRIMARY KEY AUTOINCREMENT,
    "RoleId" TEXT NOT NULL,
    "ClaimType" TEXT NULL,
    "ClaimValue" TEXT NULL,
    CONSTRAINT "FK_AspNetRoleClaims_AspNetRoles_RoleId" FOREIGN KEY ("RoleId") REFERENCES "AspNetRoles" ("Id") ON DELETE CASCADE
);

CREATE TABLE "AspNetUserClaims" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_AspNetUserClaims" PRIMARY KEY AUTOINCREMENT,
    "UserId" TEXT NOT NULL,
    "ClaimType" TEXT NULL,
    "ClaimValue" TEXT NULL,
    CONSTRAINT "FK_AspNetUserClaims_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE
);

CREATE TABLE "AspNetUserLogins" (
    "LoginProvider" TEXT NOT NULL,
    "ProviderKey" TEXT NOT NULL,
    "ProviderDisplayName" TEXT NULL,
    "UserId" TEXT NOT NULL,
    CONSTRAINT "PK_AspNetUserLogins" PRIMARY KEY ("LoginProvider", "ProviderKey"),
    CONSTRAINT "FK_AspNetUserLogins_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE
);

CREATE TABLE "AspNetUserRoles" (
    "UserId" TEXT NOT NULL,
    "RoleId" TEXT NOT NULL,
    CONSTRAINT "PK_AspNetUserRoles" PRIMARY KEY ("UserId", "RoleId"),
    CONSTRAINT "FK_AspNetUserRoles_AspNetRoles_RoleId" FOREIGN KEY ("RoleId") REFERENCES "AspNetRoles" ("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_AspNetUserRoles_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE
);

CREATE TABLE "AspNetUserTokens" (
    "UserId" TEXT NOT NULL,
    "LoginProvider" TEXT NOT NULL,
    "Name" TEXT NOT NULL,
    "Value" TEXT NULL,
    CONSTRAINT "PK_AspNetUserTokens" PRIMARY KEY ("UserId", "LoginProvider", "Name"),
    CONSTRAINT "FK_AspNetUserTokens_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE
);

CREATE TABLE "Ratings" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_Ratings" PRIMARY KEY AUTOINCREMENT,
    "UserId" TEXT NOT NULL,
    "TmdbId" INTEGER NOT NULL,
    "MediaType" TEXT NOT NULL,
    "Stars" REAL NOT NULL,
    "UpdatedUtc" TEXT NOT NULL,
    "IsSample" INTEGER NOT NULL,
    CONSTRAINT "CK_Ratings_Stars" CHECK (Stars >= 0.5 AND Stars <= 5),
    CONSTRAINT "FK_Ratings_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE
);

CREATE TABLE "Reviews" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_Reviews" PRIMARY KEY AUTOINCREMENT,
    "UserId" TEXT NOT NULL,
    "TmdbId" INTEGER NOT NULL,
    "MediaType" TEXT NOT NULL,
    "Body" TEXT NOT NULL,
    "CreatedUtc" TEXT NOT NULL,
    "UpdatedUtc" TEXT NULL,
    "IsSample" INTEGER NOT NULL,
    "IsRemoved" INTEGER NOT NULL,
    "RemovedReason" TEXT NULL,
    CONSTRAINT "FK_Reviews_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE
);

CREATE TABLE "UserPreferences" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_UserPreferences" PRIMARY KEY AUTOINCREMENT,
    "UserId" TEXT NOT NULL,
    "FavoriteGenres" TEXT NOT NULL,
    "AvoidGenres" TEXT NOT NULL,
    CONSTRAINT "FK_UserPreferences_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE
);

CREATE TABLE "Watchlists" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_Watchlists" PRIMARY KEY AUTOINCREMENT,
    "UserId" TEXT NOT NULL,
    "Name" TEXT NOT NULL,
    "CreatedUtc" TEXT NOT NULL,
    CONSTRAINT "FK_Watchlists_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE
);

CREATE TABLE "WatchlistItems" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_WatchlistItems" PRIMARY KEY AUTOINCREMENT,
    "WatchlistId" INTEGER NOT NULL,
    "TmdbId" INTEGER NOT NULL,
    "MediaType" TEXT NOT NULL,
    "Status" TEXT NOT NULL,
    "AddedUtc" TEXT NOT NULL,
    "UpdatedUtc" TEXT NOT NULL,
    "Title" TEXT NOT NULL,
    "PosterPath" TEXT NULL,
    "Year" INTEGER NULL,
    CONSTRAINT "FK_WatchlistItems_Watchlists_WatchlistId" FOREIGN KEY ("WatchlistId") REFERENCES "Watchlists" ("Id") ON DELETE CASCADE
);

CREATE INDEX "IX_AspNetRoleClaims_RoleId" ON "AspNetRoleClaims" ("RoleId");

CREATE UNIQUE INDEX "RoleNameIndex" ON "AspNetRoles" ("NormalizedName");

CREATE INDEX "IX_AspNetUserClaims_UserId" ON "AspNetUserClaims" ("UserId");

CREATE INDEX "IX_AspNetUserLogins_UserId" ON "AspNetUserLogins" ("UserId");

CREATE INDEX "IX_AspNetUserRoles_RoleId" ON "AspNetUserRoles" ("RoleId");

CREATE INDEX "EmailIndex" ON "AspNetUsers" ("NormalizedEmail");

CREATE UNIQUE INDEX "UserNameIndex" ON "AspNetUsers" ("NormalizedUserName");

CREATE INDEX "IX_Ratings_TmdbId_MediaType" ON "Ratings" ("TmdbId", "MediaType");

CREATE UNIQUE INDEX "IX_Ratings_UserId_TmdbId_MediaType" ON "Ratings" ("UserId", "TmdbId", "MediaType");

CREATE INDEX "IX_Reviews_TmdbId_MediaType" ON "Reviews" ("TmdbId", "MediaType");

CREATE UNIQUE INDEX "IX_Reviews_UserId_TmdbId_MediaType" ON "Reviews" ("UserId", "TmdbId", "MediaType");

CREATE INDEX "IX_TmdbCache_ExpiresUtc" ON "TmdbCache" ("ExpiresUtc");

CREATE UNIQUE INDEX "IX_TmdbCache_Key" ON "TmdbCache" ("Key");

CREATE UNIQUE INDEX "IX_UserPreferences_UserId" ON "UserPreferences" ("UserId");

CREATE INDEX "IX_WatchlistItems_Status" ON "WatchlistItems" ("Status");

CREATE UNIQUE INDEX "IX_WatchlistItems_WatchlistId_TmdbId_MediaType" ON "WatchlistItems" ("WatchlistId", "TmdbId", "MediaType");

CREATE INDEX "IX_Watchlists_UserId" ON "Watchlists" ("UserId");

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261118160007_InitialCreate', '10.0.15');

COMMIT;

BEGIN TRANSACTION;
ALTER TABLE "Reviews" ADD "RemovedBy" TEXT NULL;

ALTER TABLE "Reviews" ADD "RemovedUtc" TEXT NULL;

ALTER TABLE "Reviews" ADD "Title" TEXT NOT NULL DEFAULT '';

CREATE INDEX "IX_Reviews_IsRemoved_CreatedUtc" ON "Reviews" ("IsRemoved", "CreatedUtc");

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261118163118_AddReviewTitleAndModeration', '10.0.15');

COMMIT;

BEGIN TRANSACTION;
ALTER TABLE "AspNetUsers" ADD "IsProfilePublic" INTEGER NOT NULL DEFAULT 0;

ALTER TABLE "AspNetUsers" ADD "ShowInSimilarity" INTEGER NOT NULL DEFAULT 0;

CREATE TABLE "Follows" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_Follows" PRIMARY KEY AUTOINCREMENT,
    "FollowerId" TEXT NOT NULL,
    "FolloweeId" TEXT NOT NULL,
    "CreatedUtc" TEXT NOT NULL,
    CONSTRAINT "CK_Follows_NoSelf" CHECK (FollowerId <> FolloweeId),
    CONSTRAINT "FK_Follows_AspNetUsers_FolloweeId" FOREIGN KEY ("FolloweeId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_Follows_AspNetUsers_FollowerId" FOREIGN KEY ("FollowerId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE
);

CREATE INDEX "IX_Follows_FolloweeId" ON "Follows" ("FolloweeId");

CREATE UNIQUE INDEX "IX_Follows_FollowerId_FolloweeId" ON "Follows" ("FollowerId", "FolloweeId");

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261124131234_AddFollowsAndPrivacy', '10.0.15');

COMMIT;

BEGIN TRANSACTION;
CREATE TABLE "Conversations" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_Conversations" PRIMARY KEY AUTOINCREMENT,
    "UserLowId" TEXT NOT NULL,
    "UserHighId" TEXT NOT NULL,
    "CreatedUtc" TEXT NOT NULL,
    "LastMessageId" INTEGER NULL,
    "LastMessageUtc" TEXT NOT NULL,
    "LowLastReadMessageId" INTEGER NULL,
    "HighLastReadMessageId" INTEGER NULL,
    CONSTRAINT "CK_Conversations_PairOrder" CHECK (UserLowId < UserHighId),
    CONSTRAINT "FK_Conversations_AspNetUsers_UserHighId" FOREIGN KEY ("UserHighId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_Conversations_AspNetUsers_UserLowId" FOREIGN KEY ("UserLowId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE
);

CREATE TABLE "MemberBlocks" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_MemberBlocks" PRIMARY KEY AUTOINCREMENT,
    "BlockerId" TEXT NOT NULL,
    "BlockedId" TEXT NOT NULL,
    "CreatedUtc" TEXT NOT NULL,
    CONSTRAINT "CK_MemberBlocks_NoSelf" CHECK (BlockerId <> BlockedId),
    CONSTRAINT "FK_MemberBlocks_AspNetUsers_BlockedId" FOREIGN KEY ("BlockedId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_MemberBlocks_AspNetUsers_BlockerId" FOREIGN KEY ("BlockerId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE
);

CREATE TABLE "MessageReports" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_MessageReports" PRIMARY KEY AUTOINCREMENT,
    "MessageId" INTEGER NOT NULL,
    "ReporterId" TEXT NOT NULL,
    "ReportedUserId" TEXT NOT NULL,
    "SnapshotBody" TEXT NOT NULL,
    "SnapshotSentUtc" TEXT NOT NULL,
    "SnapshotSenderUserName" TEXT NOT NULL,
    "Reason" TEXT NOT NULL,
    "Note" TEXT NULL,
    "Status" TEXT NOT NULL,
    "CreatedUtc" TEXT NOT NULL,
    "ReviewedBy" TEXT NULL,
    "ReviewedUtc" TEXT NULL,
    "ResolutionNote" TEXT NULL,
    CONSTRAINT "CK_MessageReports_NoSelf" CHECK (ReporterId <> ReportedUserId),
    CONSTRAINT "FK_MessageReports_AspNetUsers_ReportedUserId" FOREIGN KEY ("ReportedUserId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_MessageReports_AspNetUsers_ReporterId" FOREIGN KEY ("ReporterId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE
);

CREATE TABLE "Messages" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_Messages" PRIMARY KEY AUTOINCREMENT,
    "ConversationId" INTEGER NOT NULL,
    "SenderId" TEXT NOT NULL,
    "Body" TEXT NOT NULL,
    "CreatedUtc" TEXT NOT NULL,
    "DeletedUtc" TEXT NULL,
    "ClientToken" TEXT NULL,
    CONSTRAINT "CK_Messages_Body" CHECK ((DeletedUtc IS NULL AND length(Body) BETWEEN 1 AND 2000) OR (DeletedUtc IS NOT NULL AND Body = '')),
    CONSTRAINT "FK_Messages_AspNetUsers_SenderId" FOREIGN KEY ("SenderId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_Messages_Conversations_ConversationId" FOREIGN KEY ("ConversationId") REFERENCES "Conversations" ("Id") ON DELETE CASCADE
);

CREATE INDEX "IX_Conversations_UserHighId_LastMessageUtc" ON "Conversations" ("UserHighId", "LastMessageUtc");

CREATE INDEX "IX_Conversations_UserLowId_LastMessageUtc" ON "Conversations" ("UserLowId", "LastMessageUtc");

CREATE UNIQUE INDEX "IX_Conversations_UserLowId_UserHighId" ON "Conversations" ("UserLowId", "UserHighId");

CREATE INDEX "IX_MemberBlocks_BlockedId" ON "MemberBlocks" ("BlockedId");

CREATE UNIQUE INDEX "IX_MemberBlocks_BlockerId_BlockedId" ON "MemberBlocks" ("BlockerId", "BlockedId");

CREATE INDEX "IX_MessageReports_ReportedUserId" ON "MessageReports" ("ReportedUserId");

CREATE UNIQUE INDEX "IX_MessageReports_ReporterId_MessageId" ON "MessageReports" ("ReporterId", "MessageId");

CREATE INDEX "IX_MessageReports_Status_CreatedUtc" ON "MessageReports" ("Status", "CreatedUtc");

CREATE INDEX "IX_Messages_ConversationId_Id" ON "Messages" ("ConversationId", "Id");

CREATE UNIQUE INDEX "IX_Messages_SenderId_ClientToken" ON "Messages" ("SenderId", "ClientToken");

CREATE INDEX "IX_Messages_SenderId_CreatedUtc" ON "Messages" ("SenderId", "CreatedUtc");

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261126181918_AddMessaging', '10.0.15');

COMMIT;

BEGIN TRANSACTION;
ALTER TABLE "Conversations" ADD "StartedById" TEXT NULL;

CREATE TABLE "FeedLikes" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_FeedLikes" PRIMARY KEY AUTOINCREMENT,
    "UserId" TEXT NOT NULL,
    "ActivityKey" TEXT NOT NULL,
    "CreatedUtc" TEXT NOT NULL,
    CONSTRAINT "CK_FeedLikes_Key" CHECK (length(ActivityKey) > 0),
    CONSTRAINT "FK_FeedLikes_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE
);

CREATE INDEX "IX_Conversations_StartedById_CreatedUtc" ON "Conversations" ("StartedById", "CreatedUtc");

CREATE INDEX "IX_FeedLikes_ActivityKey" ON "FeedLikes" ("ActivityKey");

CREATE UNIQUE INDEX "IX_FeedLikes_UserId_ActivityKey" ON "FeedLikes" ("UserId", "ActivityKey");

CREATE TABLE "ef_temp_Conversations" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_Conversations" PRIMARY KEY AUTOINCREMENT,
    "CreatedUtc" TEXT NOT NULL,
    "HighLastReadMessageId" INTEGER NULL,
    "LastMessageId" INTEGER NULL,
    "LastMessageUtc" TEXT NOT NULL,
    "LowLastReadMessageId" INTEGER NULL,
    "StartedById" TEXT NULL,
    "UserHighId" TEXT NOT NULL,
    "UserLowId" TEXT NOT NULL,
    CONSTRAINT "CK_Conversations_PairOrder" CHECK (UserLowId < UserHighId),
    CONSTRAINT "CK_Conversations_Starter" CHECK (StartedById IS NULL OR StartedById = UserLowId OR StartedById = UserHighId),
    CONSTRAINT "FK_Conversations_AspNetUsers_UserHighId" FOREIGN KEY ("UserHighId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_Conversations_AspNetUsers_UserLowId" FOREIGN KEY ("UserLowId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE
);

INSERT INTO "ef_temp_Conversations" ("Id", "CreatedUtc", "HighLastReadMessageId", "LastMessageId", "LastMessageUtc", "LowLastReadMessageId", "StartedById", "UserHighId", "UserLowId")
SELECT "Id", "CreatedUtc", "HighLastReadMessageId", "LastMessageId", "LastMessageUtc", "LowLastReadMessageId", "StartedById", "UserHighId", "UserLowId"
FROM "Conversations";

COMMIT;

PRAGMA foreign_keys = 0;

BEGIN TRANSACTION;
DROP TABLE "Conversations";

ALTER TABLE "ef_temp_Conversations" RENAME TO "Conversations";

COMMIT;

PRAGMA foreign_keys = 1;

BEGIN TRANSACTION;
CREATE INDEX "IX_Conversations_StartedById_CreatedUtc" ON "Conversations" ("StartedById", "CreatedUtc");

CREATE INDEX "IX_Conversations_UserHighId_LastMessageUtc" ON "Conversations" ("UserHighId", "LastMessageUtc");

CREATE INDEX "IX_Conversations_UserLowId_LastMessageUtc" ON "Conversations" ("UserLowId", "LastMessageUtc");

CREATE UNIQUE INDEX "IX_Conversations_UserLowId_UserHighId" ON "Conversations" ("UserLowId", "UserHighId");

COMMIT;

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261127195135_AddFeedLikesAndConversationStarter', '10.0.15');

