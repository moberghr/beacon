using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Beacon.Core.SqlServer.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddKnowledgeSources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "KnowledgeSourceId",
                schema: "beacon",
                table: "ProjectImportedDocuments",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SourceModifiedTime",
                schema: "beacon",
                table: "ProjectImportedDocuments",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceUrl",
                schema: "beacon",
                table: "ProjectImportedDocuments",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceVersion",
                schema: "beacon",
                table: "ProjectImportedDocuments",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ProjectKnowledgeSources",
                schema: "beacon",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ProjectId = table.Column<int>(type: "int", nullable: false),
                    Type = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    BaseUrl = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    SpaceKeys = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    LabelFilter = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    RootPageId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    EncryptedCredentials = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    LastSyncedTime = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastFullPassTime = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DisabledTime = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedByUserId = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ArchivedTime = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectKnowledgeSources", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProjectKnowledgeSources_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "beacon",
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProjectImportedDocuments_KnowledgeSourceId",
                schema: "beacon",
                table: "ProjectImportedDocuments",
                column: "KnowledgeSourceId");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectKnowledgeSources_ProjectId",
                schema: "beacon",
                table: "ProjectKnowledgeSources",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectKnowledgeSources_ProjectId_Name",
                schema: "beacon",
                table: "ProjectKnowledgeSources",
                columns: new[] { "ProjectId", "Name" },
                unique: true,
                filter: "[ArchivedTime] IS NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_ProjectImportedDocuments_ProjectKnowledgeSources_KnowledgeSourceId",
                schema: "beacon",
                table: "ProjectImportedDocuments",
                column: "KnowledgeSourceId",
                principalSchema: "beacon",
                principalTable: "ProjectKnowledgeSources",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ProjectImportedDocuments_ProjectKnowledgeSources_KnowledgeSourceId",
                schema: "beacon",
                table: "ProjectImportedDocuments");

            migrationBuilder.DropTable(
                name: "ProjectKnowledgeSources",
                schema: "beacon");

            migrationBuilder.DropIndex(
                name: "IX_ProjectImportedDocuments_KnowledgeSourceId",
                schema: "beacon",
                table: "ProjectImportedDocuments");

            migrationBuilder.DropColumn(
                name: "KnowledgeSourceId",
                schema: "beacon",
                table: "ProjectImportedDocuments");

            migrationBuilder.DropColumn(
                name: "SourceModifiedTime",
                schema: "beacon",
                table: "ProjectImportedDocuments");

            migrationBuilder.DropColumn(
                name: "SourceUrl",
                schema: "beacon",
                table: "ProjectImportedDocuments");

            migrationBuilder.DropColumn(
                name: "SourceVersion",
                schema: "beacon",
                table: "ProjectImportedDocuments");
        }
    }
}
