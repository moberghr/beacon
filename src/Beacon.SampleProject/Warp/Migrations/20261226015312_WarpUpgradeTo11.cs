using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Beacon.SampleProject.Warp.Migrations
{
    /// <inheritdoc />
    public partial class WarpUpgradeTo11 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_client_event_log_application_timestamp",
                schema: "warp",
                table: "client_event_log");

            migrationBuilder.AddColumn<DateTime>(
                name: "end_at",
                schema: "warp",
                table: "recurring_job",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "max_runs",
                schema: "warp",
                table: "recurring_job",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "run_count",
                schema: "warp",
                table: "recurring_job",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "time_zone_id",
                schema: "warp",
                table: "recurring_job",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "job_id",
                schema: "warp",
                table: "error_occurrence",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "fingerprint",
                schema: "warp",
                table: "client_event_log",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "error_group_release",
                schema: "warp",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    error_group_id = table.Column<Guid>(type: "uuid", nullable: false),
                    application = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    release = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    first_seen_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_error_group_release", x => x.id);
                    table.ForeignKey(
                        name: "fk_error_group_release_error_group_error_group_id",
                        column: x => x.error_group_id,
                        principalSchema: "warp",
                        principalTable: "error_group",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "received_message",
                schema: "warp",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    received_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    queue_id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    job_id = table.Column<Guid>(type: "uuid", nullable: true),
                    message_id = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    type_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    sent_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_received_message", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "sent_message",
                schema: "warp",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    queue_id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    sent_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    message_id = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    type_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    duration_ms = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sent_message", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_client_event_log_application_fingerprint_timestamp",
                schema: "warp",
                table: "client_event_log",
                columns: new[] { "application", "fingerprint", "timestamp" });

            migrationBuilder.CreateIndex(
                name: "ix_client_event_log_application_timestamp_type",
                schema: "warp",
                table: "client_event_log",
                columns: new[] { "application", "timestamp", "type" })
                .Annotation("Npgsql:IndexInclude", new[] { "session_id", "release", "fingerprint" });

            migrationBuilder.CreateIndex(
                name: "ix_error_group_release_error_group_id",
                schema: "warp",
                table: "error_group_release",
                column: "error_group_id");

            migrationBuilder.CreateIndex(
                name: "ix_received_message_queue_id_received_at_id",
                schema: "warp",
                table: "received_message",
                columns: new[] { "queue_id", "received_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_received_message_received_at",
                schema: "warp",
                table: "received_message",
                column: "received_at");

            migrationBuilder.CreateIndex(
                name: "ix_sent_message_queue_id_sent_at_id",
                schema: "warp",
                table: "sent_message",
                columns: new[] { "queue_id", "sent_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_sent_message_sent_at",
                schema: "warp",
                table: "sent_message",
                column: "sent_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "error_group_release",
                schema: "warp");

            migrationBuilder.DropTable(
                name: "received_message",
                schema: "warp");

            migrationBuilder.DropTable(
                name: "sent_message",
                schema: "warp");

            migrationBuilder.DropIndex(
                name: "ix_client_event_log_application_fingerprint_timestamp",
                schema: "warp",
                table: "client_event_log");

            migrationBuilder.DropIndex(
                name: "ix_client_event_log_application_timestamp_type",
                schema: "warp",
                table: "client_event_log");

            migrationBuilder.DropColumn(
                name: "end_at",
                schema: "warp",
                table: "recurring_job");

            migrationBuilder.DropColumn(
                name: "max_runs",
                schema: "warp",
                table: "recurring_job");

            migrationBuilder.DropColumn(
                name: "run_count",
                schema: "warp",
                table: "recurring_job");

            migrationBuilder.DropColumn(
                name: "time_zone_id",
                schema: "warp",
                table: "recurring_job");

            migrationBuilder.DropColumn(
                name: "job_id",
                schema: "warp",
                table: "error_occurrence");

            migrationBuilder.DropColumn(
                name: "fingerprint",
                schema: "warp",
                table: "client_event_log");

            migrationBuilder.CreateIndex(
                name: "ix_client_event_log_application_timestamp",
                schema: "warp",
                table: "client_event_log",
                columns: new[] { "application", "timestamp" });
        }
    }
}
