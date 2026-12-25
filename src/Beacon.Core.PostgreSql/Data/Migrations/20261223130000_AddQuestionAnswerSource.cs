using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Beacon.Core.PostgreSql.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddQuestionAnswerSource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_project_knowledge_sources_question_answers",
                schema: "beacon",
                table: "project_knowledge_sources",
                column: "project_id",
                unique: true,
                filter: "archived_time IS NULL AND type = 3");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_project_knowledge_sources_question_answers",
                schema: "beacon",
                table: "project_knowledge_sources");
        }
    }
}
