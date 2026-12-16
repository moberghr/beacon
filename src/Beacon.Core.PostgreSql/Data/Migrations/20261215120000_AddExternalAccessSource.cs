using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Beacon.Core.PostgreSql.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddExternalAccessSource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "external_access_token_issued_at",
                schema: "beacon",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "source",
                schema: "beacon",
                table: "user_roles",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "source",
                schema: "beacon",
                table: "project_members",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "external_access_token_issued_at",
                schema: "beacon",
                table: "users");

            migrationBuilder.DropColumn(
                name: "source",
                schema: "beacon",
                table: "user_roles");

            migrationBuilder.DropColumn(
                name: "source",
                schema: "beacon",
                table: "project_members");
        }
    }
}
