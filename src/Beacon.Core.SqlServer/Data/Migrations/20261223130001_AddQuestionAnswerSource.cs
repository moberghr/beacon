using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Beacon.Core.SqlServer.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddQuestionAnswerSource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_ProjectKnowledgeSources_QuestionAnswers",
                schema: "beacon",
                table: "ProjectKnowledgeSources",
                column: "ProjectId",
                unique: true,
                filter: "[ArchivedTime] IS NULL AND [Type] = 3");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ProjectKnowledgeSources_QuestionAnswers",
                schema: "beacon",
                table: "ProjectKnowledgeSources");
        }
    }
}
