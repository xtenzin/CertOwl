using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CertOwl.Migrations
{
    /// <inheritdoc />
    public partial class AddPublicIpSourceFetchStatus : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LastErrorMessage",
                table: "PublicIpSources",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastFetchedAt",
                table: "PublicIpSources",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastIp",
                table: "PublicIpSources",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LastErrorMessage",
                table: "PublicIpSources");

            migrationBuilder.DropColumn(
                name: "LastFetchedAt",
                table: "PublicIpSources");

            migrationBuilder.DropColumn(
                name: "LastIp",
                table: "PublicIpSources");
        }
    }
}
