using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Beacon.Core.SqlServer.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPushKnowledgeSources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "SpaceKeys",
                schema: "beacon",
                table: "ProjectKnowledgeSources",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(500)",
                oldMaxLength: 500);

            migrationBuilder.AlterColumn<string>(
                name: "EncryptedCredentials",
                schema: "beacon",
                table: "ProjectKnowledgeSources",
                type: "nvarchar(max)",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.AlterColumn<string>(
                name: "BaseUrl",
                schema: "beacon",
                table: "ProjectKnowledgeSources",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(500)",
                oldMaxLength: 500);

            migrationBuilder.AddColumn<string>(
                name: "PushKey",
                schema: "beacon",
                table: "ProjectKnowledgeSources",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ContentBytes",
                schema: "beacon",
                table: "ProjectImportedDocuments",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ProjectKnowledgeSourceApiKeys",
                schema: "beacon",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    KnowledgeSourceId = table.Column<int>(type: "int", nullable: false),
                    ApiKeyId = table.Column<int>(type: "int", nullable: false),
                    CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectKnowledgeSourceApiKeys", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProjectKnowledgeSourceApiKeys_ApiKeyCredentials_ApiKeyId",
                        column: x => x.ApiKeyId,
                        principalSchema: "beacon",
                        principalTable: "ApiKeyCredentials",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ProjectKnowledgeSourceApiKeys_ProjectKnowledgeSources_KnowledgeSourceId",
                        column: x => x.KnowledgeSourceId,
                        principalSchema: "beacon",
                        principalTable: "ProjectKnowledgeSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProjectKnowledgeSources_ProjectId_PushKey",
                schema: "beacon",
                table: "ProjectKnowledgeSources",
                columns: new[] { "ProjectId", "PushKey" },
                unique: true,
                filter: "[ArchivedTime] IS NULL AND [PushKey] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectKnowledgeSourceApiKeys_ApiKeyId",
                schema: "beacon",
                table: "ProjectKnowledgeSourceApiKeys",
                column: "ApiKeyId");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectKnowledgeSourceApiKeys_KnowledgeSourceId_ApiKeyId",
                schema: "beacon",
                table: "ProjectKnowledgeSourceApiKeys",
                columns: new[] { "KnowledgeSourceId", "ApiKeyId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProjectKnowledgeSourceApiKeys",
                schema: "beacon");

            migrationBuilder.DropIndex(
                name: "IX_ProjectKnowledgeSources_ProjectId_PushKey",
                schema: "beacon",
                table: "ProjectKnowledgeSources");

            migrationBuilder.DropColumn(
                name: "PushKey",
                schema: "beacon",
                table: "ProjectKnowledgeSources");

            migrationBuilder.DropColumn(
                name: "ContentBytes",
                schema: "beacon",
                table: "ProjectImportedDocuments");

            migrationBuilder.AlterColumn<string>(
                name: "SpaceKeys",
                schema: "beacon",
                table: "ProjectKnowledgeSources",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "nvarchar(500)",
                oldMaxLength: 500,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "EncryptedCredentials",
                schema: "beacon",
                table: "ProjectKnowledgeSources",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "nvarchar(max)",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "BaseUrl",
                schema: "beacon",
                table: "ProjectKnowledgeSources",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "nvarchar(500)",
                oldMaxLength: 500,
                oldNullable: true);
        }
    }
}
