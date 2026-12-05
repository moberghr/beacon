using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Beacon.Core.PostgreSql.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddKnowledgeSources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "knowledge_source_id",
                schema: "beacon",
                table: "project_imported_documents",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "source_modified_time",
                schema: "beacon",
                table: "project_imported_documents",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "source_url",
                schema: "beacon",
                table: "project_imported_documents",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "source_version",
                schema: "beacon",
                table: "project_imported_documents",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "project_knowledge_sources",
                schema: "beacon",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    project_id = table.Column<int>(type: "integer", nullable: false),
                    type = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    base_url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    space_keys = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    label_filter = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    root_page_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    encrypted_credentials = table.Column<string>(type: "text", nullable: false),
                    last_synced_time = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    last_full_pass_time = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    disabled_time = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by_user_id = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    created_time = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    archived_time = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_project_knowledge_sources", x => x.id);
                    table.ForeignKey(
                        name: "fk_project_knowledge_sources_projects_project_id",
                        column: x => x.project_id,
                        principalSchema: "beacon",
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_project_imported_documents_knowledge_source_id",
                schema: "beacon",
                table: "project_imported_documents",
                column: "knowledge_source_id");

            migrationBuilder.CreateIndex(
                name: "ix_project_knowledge_sources_project_id",
                schema: "beacon",
                table: "project_knowledge_sources",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "ix_project_knowledge_sources_project_id_name",
                schema: "beacon",
                table: "project_knowledge_sources",
                columns: new[] { "project_id", "name" },
                unique: true,
                filter: "archived_time IS NULL");

            migrationBuilder.AddForeignKey(
                name: "fk_project_imported_documents_project_knowledge_sources_knowle",
                schema: "beacon",
                table: "project_imported_documents",
                column: "knowledge_source_id",
                principalSchema: "beacon",
                principalTable: "project_knowledge_sources",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_project_imported_documents_project_knowledge_sources_knowle",
                schema: "beacon",
                table: "project_imported_documents");

            migrationBuilder.DropTable(
                name: "project_knowledge_sources",
                schema: "beacon");

            migrationBuilder.DropIndex(
                name: "ix_project_imported_documents_knowledge_source_id",
                schema: "beacon",
                table: "project_imported_documents");

            migrationBuilder.DropColumn(
                name: "knowledge_source_id",
                schema: "beacon",
                table: "project_imported_documents");

            migrationBuilder.DropColumn(
                name: "source_modified_time",
                schema: "beacon",
                table: "project_imported_documents");

            migrationBuilder.DropColumn(
                name: "source_url",
                schema: "beacon",
                table: "project_imported_documents");

            migrationBuilder.DropColumn(
                name: "source_version",
                schema: "beacon",
                table: "project_imported_documents");
        }
    }
}
