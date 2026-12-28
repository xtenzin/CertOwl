using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CertOwl.Migrations
{
    /// <inheritdoc />
    public partial class AddDdnsRecordLastRunAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "LastRunAt",
                table: "DdnsRecords",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LastRunAt",
                table: "DdnsRecords");
        }
    }
}
