using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MovieTV.Web.Data.AiMigrations
{
    /// <inheritdoc />
    public partial class AddAiRouting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AiModelPrices",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ProviderId = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    Model = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    InputUsdPer1M = table.Column<double>(type: "REAL", nullable: false),
                    OutputUsdPer1M = table.Column<double>(type: "REAL", nullable: false),
                    EffectiveFromUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    SourceUrl = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    VerifiedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiModelPrices", x => x.Id);
                    table.CheckConstraint("CK_AiModelPrices_NonNegative", "InputUsdPer1M >= 0 AND OutputUsdPer1M >= 0");
                });

            migrationBuilder.CreateTable(
                name: "AiProviderEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    ProviderId = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    Model = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    Detail = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    ActorUserId = table.Column<string>(type: "TEXT", maxLength: 450, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiProviderEvents", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AiProviderSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ProviderId = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: true),
                    Priority = table.Column<int>(type: "INTEGER", nullable: true),
                    Models = table.Column<string>(type: "TEXT", maxLength: 1500, nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 450, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiProviderSettings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AiUsageRecords",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RequestId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Attempt = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Gateway = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    UpstreamHost = table.Column<string>(type: "TEXT", maxLength: 80, nullable: true),
                    Model = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    CapacityGroup = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    Independence = table.Column<string>(type: "TEXT", maxLength: 12, nullable: false),
                    Capability = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    DataClass = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Outcome = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    HttpStatus = table.Column<int>(type: "INTEGER", nullable: true),
                    InputTokens = table.Column<int>(type: "INTEGER", nullable: false),
                    OutputTokens = table.Column<int>(type: "INTEGER", nullable: false),
                    TokensEstimated = table.Column<bool>(type: "INTEGER", nullable: false),
                    LatencyMs = table.Column<int>(type: "INTEGER", nullable: false),
                    ServedFromCache = table.Column<bool>(type: "INTEGER", nullable: false),
                    SelectionReason = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    FallbackReason = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    ErrorCode = table.Column<string>(type: "TEXT", maxLength: 60, nullable: true),
                    QuotaState = table.Column<string>(type: "TEXT", maxLength: 80, nullable: true),
                    BilledUsd = table.Column<double>(type: "REAL", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiUsageRecords", x => x.Id);
                    table.CheckConstraint("CK_AiUsageRecords_Counts", "InputTokens >= 0 AND OutputTokens >= 0 AND Attempt >= 1 AND LatencyMs >= 0");
                });

            migrationBuilder.CreateIndex(
                name: "IX_AiModelPrices_ProviderId_Model_EffectiveFromUtc",
                table: "AiModelPrices",
                columns: new[] { "ProviderId", "Model", "EffectiveFromUtc" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AiProviderEvents_CreatedUtc",
                table: "AiProviderEvents",
                column: "CreatedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_AiProviderEvents_ProviderId_CreatedUtc",
                table: "AiProviderEvents",
                columns: new[] { "ProviderId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AiProviderSettings_ProviderId",
                table: "AiProviderSettings",
                column: "ProviderId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AiUsageRecords_CreatedUtc",
                table: "AiUsageRecords",
                column: "CreatedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_AiUsageRecords_Gateway_CreatedUtc",
                table: "AiUsageRecords",
                columns: new[] { "Gateway", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AiUsageRecords_RequestId",
                table: "AiUsageRecords",
                column: "RequestId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AiModelPrices");

            migrationBuilder.DropTable(
                name: "AiProviderEvents");

            migrationBuilder.DropTable(
                name: "AiProviderSettings");

            migrationBuilder.DropTable(
                name: "AiUsageRecords");
        }
    }
}
