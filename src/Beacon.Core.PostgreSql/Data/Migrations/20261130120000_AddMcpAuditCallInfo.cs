using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Beacon.Core.PostgreSql.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddMcpAuditCallInfo : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "caller_name",
                schema: "beacon",
                table: "mcp_audit_logs",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "client_name",
                schema: "beacon",
                table: "mcp_audit_logs",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "client_version",
                schema: "beacon",
                table: "mcp_audit_logs",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "http_status_code",
                schema: "beacon",
                table: "mcp_audit_logs",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "response_bytes",
                schema: "beacon",
                table: "mcp_audit_logs",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "caller_name",
                schema: "beacon",
                table: "mcp_audit_logs");

            migrationBuilder.DropColumn(
                name: "client_name",
                schema: "beacon",
                table: "mcp_audit_logs");

            migrationBuilder.DropColumn(
                name: "client_version",
                schema: "beacon",
                table: "mcp_audit_logs");

            migrationBuilder.DropColumn(
                name: "http_status_code",
                schema: "beacon",
                table: "mcp_audit_logs");

            migrationBuilder.DropColumn(
                name: "response_bytes",
                schema: "beacon",
                table: "mcp_audit_logs");
        }
    }
}
