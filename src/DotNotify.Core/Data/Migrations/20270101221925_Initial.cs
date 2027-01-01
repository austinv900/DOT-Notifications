using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DotNotify.Core.Data.Migrations;

/// <inheritdoc />
public partial class _20270101221925_Initial : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Audit",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                At = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                UserId = table.Column<ulong>(type: "bigint unsigned", nullable: false),
                UserName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false, collation: "utf8mb4_bin"),
                GuildId = table.Column<ulong>(type: "bigint unsigned", nullable: true),
                Action = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false, collation: "utf8mb4_bin")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Audit", x => x.Id);
            })
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "Changes",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                SourceId = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "utf8mb4_bin"),
                ReportId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_bin"),
                Type = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false, collation: "utf8mb4_bin"),
                Old = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_bin"),
                New = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_bin"),
                At = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Changes", x => x.Id);
            })
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "DisabledItems",
            columns: table => new
            {
                GuildId = table.Column<ulong>(type: "bigint unsigned", nullable: false),
                Type = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false, collation: "utf8mb4_bin"),
                Key = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_bin")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DisabledItems", x => new { x.GuildId, x.Type, x.Key });
            })
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "Guilds",
            columns: table => new
            {
                Id = table.Column<ulong>(type: "bigint unsigned", nullable: false),
                Name = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false, collation: "utf8mb4_bin"),
                Present = table.Column<bool>(type: "tinyint(1)", nullable: false),
                JoinedAt = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Guilds", x => x.Id);
            })
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "PluginSettings",
            columns: table => new
            {
                PluginId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_bin"),
                Key = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_bin"),
                Value = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin"),
                Encrypted = table.Column<bool>(type: "tinyint(1)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PluginSettings", x => new { x.PluginId, x.Key });
            })
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "Plugins",
            columns: table => new
            {
                Id = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_bin"),
                Enabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                Folder = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true, collation: "utf8mb4_bin"),
                Sha256 = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true, collation: "utf8mb4_bin"),
                StagedFolder = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true, collation: "utf8mb4_bin"),
                StagedSha256 = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true, collation: "utf8mb4_bin"),
                StagedName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true, collation: "utf8mb4_bin"),
                StagedVersion = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true, collation: "utf8mb4_bin"),
                StagedAt = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Plugins", x => x.Id);
            })
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "Reports",
            columns: table => new
            {
                SourceId = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "utf8mb4_bin"),
                ReportId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_bin"),
                Kind = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false, collation: "utf8mb4_bin"),
                Report = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin"),
                MissingCount = table.Column<int>(type: "int", nullable: false),
                LastSeen = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                LastChanged = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Reports", x => new { x.SourceId, x.ReportId });
            })
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "Sources",
            columns: table => new
            {
                SourceId = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "utf8mb4_bin"),
                LastAttempt = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                LastSuccess = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                LastError = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true, collation: "utf8mb4_bin"),
                Failures = table.Column<int>(type: "int", nullable: false),
                EmptyResults = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Sources", x => x.SourceId);
            })
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "Subscriptions",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                GuildId = table.Column<ulong>(type: "bigint unsigned", nullable: false),
                ChannelId = table.Column<ulong>(type: "bigint unsigned", nullable: false),
                SourceId = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "utf8mb4_bin"),
                ReportIds = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin"),
                Road = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true, collation: "utf8mb4_bin"),
                MinStatus = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false, collation: "utf8mb4_bin"),
                Detail = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false, collation: "utf8mb4_bin"),
                PingRoleId = table.Column<ulong>(type: "bigint unsigned", nullable: true),
                Paused = table.Column<bool>(type: "tinyint(1)", nullable: false),
                PauseReason = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true, collation: "utf8mb4_bin"),
                CreatedBy = table.Column<ulong>(type: "bigint unsigned", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Subscriptions", x => x.Id);
            })
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "UserGuilds",
            columns: table => new
            {
                UserId = table.Column<ulong>(type: "bigint unsigned", nullable: false),
                GuildId = table.Column<ulong>(type: "bigint unsigned", nullable: false),
                Name = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false, collation: "utf8mb4_bin")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_UserGuilds", x => new { x.UserId, x.GuildId });
            })
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "Deliveries",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                SubscriptionId = table.Column<long>(type: "bigint", nullable: false),
                ChangeId = table.Column<long>(type: "bigint", nullable: false),
                GuildId = table.Column<ulong>(type: "bigint unsigned", nullable: false),
                ChannelId = table.Column<ulong>(type: "bigint unsigned", nullable: false),
                ReportId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_bin"),
                State = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false, collation: "utf8mb4_bin"),
                Attempts = table.Column<int>(type: "int", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                NextAttempt = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                SentAt = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                MessageId = table.Column<ulong>(type: "bigint unsigned", nullable: true),
                Superseded = table.Column<bool>(type: "tinyint(1)", nullable: false),
                Error = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true, collation: "utf8mb4_bin")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Deliveries", x => x.Id);
                table.ForeignKey(
                    name: "FK_Deliveries_Changes_ChangeId",
                    column: x => x.ChangeId,
                    principalTable: "Changes",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_Deliveries_Subscriptions_SubscriptionId",
                    column: x => x.SubscriptionId,
                    principalTable: "Subscriptions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            })
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateIndex(
            name: "IX_Audit_At",
            table: "Audit",
            column: "At");

        migrationBuilder.CreateIndex(
            name: "IX_Changes_At",
            table: "Changes",
            column: "At");

        migrationBuilder.CreateIndex(
            name: "IX_Deliveries_ChangeId",
            table: "Deliveries",
            column: "ChangeId");

        migrationBuilder.CreateIndex(
            name: "IX_Deliveries_GuildId",
            table: "Deliveries",
            column: "GuildId");

        migrationBuilder.CreateIndex(
            name: "IX_Deliveries_State_NextAttempt",
            table: "Deliveries",
            columns: new[] { "State", "NextAttempt" });

        migrationBuilder.CreateIndex(
            name: "IX_Deliveries_SubscriptionId_ChangeId",
            table: "Deliveries",
            columns: new[] { "SubscriptionId", "ChangeId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Deliveries_SubscriptionId_ReportId",
            table: "Deliveries",
            columns: new[] { "SubscriptionId", "ReportId" });

        migrationBuilder.CreateIndex(
            name: "IX_Subscriptions_GuildId",
            table: "Subscriptions",
            column: "GuildId");

        migrationBuilder.CreateIndex(
            name: "IX_Subscriptions_SourceId",
            table: "Subscriptions",
            column: "SourceId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Audit");

        migrationBuilder.DropTable(
            name: "Deliveries");

        migrationBuilder.DropTable(
            name: "DisabledItems");

        migrationBuilder.DropTable(
            name: "Guilds");

        migrationBuilder.DropTable(
            name: "PluginSettings");

        migrationBuilder.DropTable(
            name: "Plugins");

        migrationBuilder.DropTable(
            name: "Reports");

        migrationBuilder.DropTable(
            name: "Sources");

        migrationBuilder.DropTable(
            name: "UserGuilds");

        migrationBuilder.DropTable(
            name: "Changes");

        migrationBuilder.DropTable(
            name: "Subscriptions");
    }
}
