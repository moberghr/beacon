using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Beacon.Core.PostgreSql.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddDocumentAudience : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "audience",
                schema: "beacon",
                table: "project_knowledge_sources",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "host_audience",
                schema: "beacon",
                table: "project_imported_documents",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "max_document_audience",
                schema: "beacon",
                table: "api_key_credentials",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "audience",
                schema: "beacon",
                table: "project_knowledge_sources");

            migrationBuilder.DropColumn(
                name: "host_audience",
                schema: "beacon",
                table: "project_imported_documents");

            migrationBuilder.DropColumn(
                name: "max_document_audience",
                schema: "beacon",
                table: "api_key_credentials");
        }
    }
}
