using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Beacon.Core.SqlServer.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddExternalAccessSource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ExternalAccessTokenIssuedAt",
                schema: "beacon",
                table: "Users",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Source",
                schema: "beacon",
                table: "UserRoles",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "Source",
                schema: "beacon",
                table: "ProjectMembers",
                type: "int",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ExternalAccessTokenIssuedAt",
                schema: "beacon",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "Source",
                schema: "beacon",
                table: "UserRoles");

            migrationBuilder.DropColumn(
                name: "Source",
                schema: "beacon",
                table: "ProjectMembers");
        }
    }
}
