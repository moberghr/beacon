using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Beacon.Core.SqlServer.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddDocumentAudience : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Audience",
                schema: "beacon",
                table: "ProjectKnowledgeSources",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "HostAudience",
                schema: "beacon",
                table: "ProjectImportedDocuments",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "MaxDocumentAudience",
                schema: "beacon",
                table: "ApiKeyCredentials",
                type: "int",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Audience",
                schema: "beacon",
                table: "ProjectKnowledgeSources");

            migrationBuilder.DropColumn(
                name: "HostAudience",
                schema: "beacon",
                table: "ProjectImportedDocuments");

            migrationBuilder.DropColumn(
                name: "MaxDocumentAudience",
                schema: "beacon",
                table: "ApiKeyCredentials");
        }
    }
}
