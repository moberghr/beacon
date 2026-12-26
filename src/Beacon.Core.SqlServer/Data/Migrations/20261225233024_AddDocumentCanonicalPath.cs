using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Beacon.Core.SqlServer.Data.Migrations
{
    /// <summary>
    /// The folded path a write seeks its documents by, and an index that counts a source's live documents. The rows with a
    /// plain ASCII path are filled here: there upper-casing is the same in SQL Server and in .NET. For any other letter it is not,
    /// so those stay null and are filled by the writes of their source (<c>ImportedDocumentWriter</c>), which until then
    /// compare them one by one.
    /// </summary>
    public partial class AddDocumentCanonicalPath : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CanonicalPath",
                schema: "beacon",
                table: "ProjectImportedDocuments",
                type: "nvarchar(400)",
                maxLength: 400,
                nullable: true);

            // Through EXEC, so a generated script compiles it only once the column exists.
            migrationBuilder.Sql(
                """
                EXEC(N'UPDATE beacon.ProjectImportedDocuments
                SET CanonicalPath = UPPER(Path COLLATE Latin1_General_BIN2)
                WHERE Path COLLATE Latin1_General_BIN2 NOT LIKE N''%[^ -~]%'';');
                """);

            migrationBuilder.CreateIndex(
                name: "IX_ProjectImportedDocuments_ProjectId_CanonicalPath",
                schema: "beacon",
                table: "ProjectImportedDocuments",
                columns: new[] { "ProjectId", "CanonicalPath" });

            migrationBuilder.CreateIndex(
                name: "IX_ProjectImportedDocuments_ProjectId_SourceKey_ArchivedTime_ContentBytes",
                schema: "beacon",
                table: "ProjectImportedDocuments",
                columns: new[] { "ProjectId", "SourceKey", "ArchivedTime", "ContentBytes" },
                filter: "[ArchivedTime] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ProjectImportedDocuments_ProjectId_CanonicalPath",
                schema: "beacon",
                table: "ProjectImportedDocuments");

            migrationBuilder.DropIndex(
                name: "IX_ProjectImportedDocuments_ProjectId_SourceKey_ArchivedTime_ContentBytes",
                schema: "beacon",
                table: "ProjectImportedDocuments");

            migrationBuilder.DropColumn(
                name: "CanonicalPath",
                schema: "beacon",
                table: "ProjectImportedDocuments");
        }
    }
}
