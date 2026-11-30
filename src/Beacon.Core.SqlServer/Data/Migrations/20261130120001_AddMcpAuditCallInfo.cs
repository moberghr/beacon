using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Beacon.Core.SqlServer.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddMcpAuditCallInfo : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CallerName",
                schema: "beacon",
                table: "McpAuditLogs",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ClientName",
                schema: "beacon",
                table: "McpAuditLogs",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ClientVersion",
                schema: "beacon",
                table: "McpAuditLogs",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "HttpStatusCode",
                schema: "beacon",
                table: "McpAuditLogs",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ResponseBytes",
                schema: "beacon",
                table: "McpAuditLogs",
                type: "int",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CallerName",
                schema: "beacon",
                table: "McpAuditLogs");

            migrationBuilder.DropColumn(
                name: "ClientName",
                schema: "beacon",
                table: "McpAuditLogs");

            migrationBuilder.DropColumn(
                name: "ClientVersion",
                schema: "beacon",
                table: "McpAuditLogs");

            migrationBuilder.DropColumn(
                name: "HttpStatusCode",
                schema: "beacon",
                table: "McpAuditLogs");

            migrationBuilder.DropColumn(
                name: "ResponseBytes",
                schema: "beacon",
                table: "McpAuditLogs");
        }
    }
}
