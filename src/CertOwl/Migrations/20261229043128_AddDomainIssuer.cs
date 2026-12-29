using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CertOwl.Migrations
{
    /// <inheritdoc />
    public partial class AddDomainIssuer : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Issuer",
                table: "Domains",
                type: "TEXT",
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Issuer",
                table: "Domains");
        }
    }
}
