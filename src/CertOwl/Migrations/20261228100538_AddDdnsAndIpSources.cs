using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CertOwl.Migrations
{
    /// <inheritdoc />
    public partial class AddDdnsAndIpSources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ActivityLogs_Domains_DomainId",
                table: "ActivityLogs");

            migrationBuilder.DropIndex(
                name: "IX_ActivityLogs_DomainId",
                table: "ActivityLogs");

            migrationBuilder.RenameColumn(
                name: "DomainId",
                table: "ActivityLogs",
                newName: "TargetId");

            migrationBuilder.AddColumn<string>(
                name: "TargetType",
                table: "ActivityLogs",
                type: "TEXT",
                nullable: true);

            // Backfill: rows migrated from the old domain_id column belong to certificate domains
            migrationBuilder.Sql(
                "UPDATE \"ActivityLogs\" SET \"TargetType\" = 'domain' WHERE \"TargetId\" IS NOT NULL AND \"TargetType\" IS NULL;");

            migrationBuilder.CreateTable(
                name: "PublicIpSources",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Provider = table.Column<string>(type: "TEXT", nullable: false),
                    ParseRule = table.Column<string>(type: "TEXT", nullable: false),
                    Url = table.Column<string>(type: "TEXT", nullable: false),
                    AddressFamily = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PublicIpSources", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DdnsRecords",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Domain = table.Column<string>(type: "TEXT", nullable: false),
                    DnsAuthConfigId = table.Column<int>(type: "INTEGER", nullable: false),
                    IpSourceId = table.Column<int>(type: "INTEGER", nullable: false),
                    UpdateIntervalSeconds = table.Column<int>(type: "INTEGER", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    CurrentIp = table.Column<string>(type: "TEXT", nullable: false),
                    LastUpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastResult = table.Column<string>(type: "TEXT", nullable: false),
                    LastErrorMessage = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DdnsRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DdnsRecords_DnsAuthConfigs_DnsAuthConfigId",
                        column: x => x.DnsAuthConfigId,
                        principalTable: "DnsAuthConfigs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DdnsRecords_PublicIpSources_IpSourceId",
                        column: x => x.IpSourceId,
                        principalTable: "PublicIpSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ActivityLogs_TargetType_TargetId",
                table: "ActivityLogs",
                columns: new[] { "TargetType", "TargetId" });

            migrationBuilder.CreateIndex(
                name: "IX_DdnsRecords_DnsAuthConfigId",
                table: "DdnsRecords",
                column: "DnsAuthConfigId");

            migrationBuilder.CreateIndex(
                name: "IX_DdnsRecords_Domain",
                table: "DdnsRecords",
                column: "Domain",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DdnsRecords_IpSourceId",
                table: "DdnsRecords",
                column: "IpSourceId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DdnsRecords");

            migrationBuilder.DropTable(
                name: "PublicIpSources");

            migrationBuilder.DropIndex(
                name: "IX_ActivityLogs_TargetType_TargetId",
                table: "ActivityLogs");

            migrationBuilder.DropColumn(
                name: "TargetType",
                table: "ActivityLogs");

            migrationBuilder.RenameColumn(
                name: "TargetId",
                table: "ActivityLogs",
                newName: "DomainId");

            migrationBuilder.CreateIndex(
                name: "IX_ActivityLogs_DomainId",
                table: "ActivityLogs",
                column: "DomainId");

            migrationBuilder.AddForeignKey(
                name: "FK_ActivityLogs_Domains_DomainId",
                table: "ActivityLogs",
                column: "DomainId",
                principalTable: "Domains",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }
    }
}
