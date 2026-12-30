using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Beacon.Core.PostgreSql.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPushKnowledgeSources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "space_keys",
                schema: "beacon",
                table: "project_knowledge_sources",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(500)",
                oldMaxLength: 500);

            migrationBuilder.AlterColumn<string>(
                name: "encrypted_credentials",
                schema: "beacon",
                table: "project_knowledge_sources",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<string>(
                name: "base_url",
                schema: "beacon",
                table: "project_knowledge_sources",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(500)",
                oldMaxLength: 500);

            migrationBuilder.AddColumn<string>(
                name: "push_key",
                schema: "beacon",
                table: "project_knowledge_sources",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "content_bytes",
                schema: "beacon",
                table: "project_imported_documents",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "project_knowledge_source_api_keys",
                schema: "beacon",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    knowledge_source_id = table.Column<int>(type: "integer", nullable: false),
                    api_key_id = table.Column<int>(type: "integer", nullable: false),
                    created_time = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_project_knowledge_source_api_keys", x => x.id);
                    table.ForeignKey(
                        name: "fk_project_knowledge_source_api_keys_api_key_credentials_api_k",
                        column: x => x.api_key_id,
                        principalSchema: "beacon",
                        principalTable: "api_key_credentials",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_project_knowledge_source_api_keys_project_knowledge_sources",
                        column: x => x.knowledge_source_id,
                        principalSchema: "beacon",
                        principalTable: "project_knowledge_sources",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_project_knowledge_sources_project_id_push_key",
                schema: "beacon",
                table: "project_knowledge_sources",
                columns: new[] { "project_id", "push_key" },
                unique: true,
                filter: "archived_time IS NULL AND push_key IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_project_knowledge_source_api_keys_api_key_id",
                schema: "beacon",
                table: "project_knowledge_source_api_keys",
                column: "api_key_id");

            migrationBuilder.CreateIndex(
                name: "ix_project_knowledge_source_api_keys_knowledge_source_id_api_k",
                schema: "beacon",
                table: "project_knowledge_source_api_keys",
                columns: new[] { "knowledge_source_id", "api_key_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "project_knowledge_source_api_keys",
                schema: "beacon");

            migrationBuilder.DropIndex(
                name: "ix_project_knowledge_sources_project_id_push_key",
                schema: "beacon",
                table: "project_knowledge_sources");

            migrationBuilder.DropColumn(
                name: "push_key",
                schema: "beacon",
                table: "project_knowledge_sources");

            migrationBuilder.DropColumn(
                name: "content_bytes",
                schema: "beacon",
                table: "project_imported_documents");

            migrationBuilder.AlterColumn<string>(
                name: "space_keys",
                schema: "beacon",
                table: "project_knowledge_sources",
                type: "character varying(500)",
                maxLength: 500,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "character varying(500)",
                oldMaxLength: 500,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "encrypted_credentials",
                schema: "beacon",
                table: "project_knowledge_sources",
                type: "text",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "base_url",
                schema: "beacon",
                table: "project_knowledge_sources",
                type: "character varying(500)",
                maxLength: 500,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "character varying(500)",
                oldMaxLength: 500,
                oldNullable: true);
        }
    }
}
