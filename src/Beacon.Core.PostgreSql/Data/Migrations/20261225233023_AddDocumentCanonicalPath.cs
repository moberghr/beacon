using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Beacon.Core.PostgreSql.Data.Migrations
{
    /// <summary>
    /// The folded path a write seeks its documents by, and an index that counts a source's live documents. The rows with a
    /// plain ASCII path are filled here: there upper-casing is the same in PostgreSQL and in .NET. For any other letter it is not,
    /// so those stay null and are filled by the writes of their source (<c>ImportedDocumentWriter</c>), which until then
    /// compare them one by one.
    /// </summary>
    public partial class AddDocumentCanonicalPath : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "canonical_path",
                schema: "beacon",
                table: "project_imported_documents",
                type: "character varying(400)",
                maxLength: 400,
                nullable: true);

            migrationBuilder.Sql(
                """
                UPDATE beacon.project_imported_documents
                SET canonical_path = upper(path COLLATE "C")
                WHERE path COLLATE "C" !~ '[^ -~]';
                """);

            migrationBuilder.CreateIndex(
                name: "ix_project_imported_documents_project_id_canonical_path",
                schema: "beacon",
                table: "project_imported_documents",
                columns: new[] { "project_id", "canonical_path" });

            migrationBuilder.CreateIndex(
                name: "ix_project_imported_documents_project_id_source_key_archived_t",
                schema: "beacon",
                table: "project_imported_documents",
                columns: new[] { "project_id", "source_key", "archived_time", "content_bytes" },
                filter: "archived_time IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_project_imported_documents_project_id_canonical_path",
                schema: "beacon",
                table: "project_imported_documents");

            migrationBuilder.DropIndex(
                name: "ix_project_imported_documents_project_id_source_key_archived_t",
                schema: "beacon",
                table: "project_imported_documents");

            migrationBuilder.DropColumn(
                name: "canonical_path",
                schema: "beacon",
                table: "project_imported_documents");
        }
    }
}
