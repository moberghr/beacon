using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Beacon.SampleProject.Warp.Migrations
{
    /// <inheritdoc />
    public partial class WarpUpgradeTo8 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_job_current_state_schedule_time",
                schema: "warp",
                table: "job");

            migrationBuilder.DropIndex(
                name: "ix_job_expire_at",
                schema: "warp",
                table: "job");

            migrationBuilder.DropIndex(
                name: "ix_job_kind_current_state_queue_schedule_time",
                schema: "warp",
                table: "job");

            migrationBuilder.DropIndex(
                name: "ix_job_parent_job_id_current_state",
                schema: "warp",
                table: "job");

            migrationBuilder.AddColumn<string>(
                name: "dedupe_key",
                schema: "warp",
                table: "webhook_delivery",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "last_attempt_at",
                schema: "warp",
                table: "webhook_delivery",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "last_failure_reason",
                schema: "warp",
                table: "webhook_delivery",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "last_status_code",
                schema: "warp",
                table: "webhook_delivery",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "queue",
                schema: "warp",
                table: "webhook_delivery",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "track_endpoint_health",
                schema: "warp",
                table: "webhook_delivery",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "bad_values",
                schema: "warp",
                table: "slo_definition",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "baseline_days",
                schema: "warp",
                table: "slo_definition",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "comparison",
                schema: "warp",
                table: "slo_definition",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "gauge_aggregate",
                schema: "warp",
                table: "slo_definition",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "good_values",
                schema: "warp",
                table: "slo_definition",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ratio_tag",
                schema: "warp",
                table: "slo_definition",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "secondary_metric",
                schema: "warp",
                table: "slo_definition",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "secondary_tag_filter",
                schema: "warp",
                table: "slo_definition",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "tag_filter",
                schema: "warp",
                table: "slo_definition",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "task_name",
                schema: "warp",
                table: "server_log",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "clock_offset_ms",
                schema: "warp",
                table: "server",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "coordination_version",
                schema: "warp",
                table: "server",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "final_state",
                schema: "warp",
                table: "recurring_job_log",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "next_slot_utc",
                schema: "warp",
                table: "rate_limit_bucket",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "run_id",
                schema: "warp",
                table: "job",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "application_deploy",
                schema: "warp",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    application = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    version = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    environment = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    first_seen_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    instance_id = table.Column<Guid>(type: "uuid", nullable: false),
                    instance_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_application_deploy", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "cluster_task",
                schema: "warp",
                columns: table => new
                {
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    interval_seconds = table.Column<double>(type: "double precision", nullable: true),
                    next_run_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    lease_until = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    claimed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    claimed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    run_requested_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    last_run_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    last_server_id = table.Column<Guid>(type: "uuid", nullable: true),
                    last_status = table.Column<string>(type: "text", nullable: true),
                    last_message = table.Column<string>(type: "text", nullable: true),
                    last_duration_ms = table.Column<double>(type: "double precision", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cluster_task", x => x.name);
                });

            migrationBuilder.CreateTable(
                name: "metric_annotation",
                schema: "warp",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    target = table.Column<int>(type: "integer", nullable: false),
                    instrument = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    tag_filter = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    slo_definition_id = table.Column<int>(type: "integer", nullable: true),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    author = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    starts_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ends_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    acknowledged_noise = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_metric_annotation", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "metric_board",
                schema: "warp",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    position = table.Column<int>(type: "integer", nullable: false),
                    application = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    is_default = table.Column<bool>(type: "boolean", nullable: false),
                    seed_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_metric_board", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "metric_board_tile",
                schema: "warp",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    board_id = table.Column<int>(type: "integer", nullable: true),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    instrument = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    application = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    tag_filter = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    kind = table.Column<int>(type: "integer", nullable: false),
                    chart_query = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    slo_definition_id = table.Column<int>(type: "integer", nullable: true),
                    ratio_tag = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    good_values = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    bad_values = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    gauge_aggregate = table.Column<int>(type: "integer", nullable: true),
                    status_rule = table.Column<int>(type: "integer", nullable: false),
                    comparison = table.Column<int>(type: "integer", nullable: true),
                    threshold = table.Column<double>(type: "double precision", nullable: true),
                    baseline_days = table.Column<int>(type: "integer", nullable: true),
                    max_deviation = table.Column<double>(type: "double precision", nullable: true),
                    deviation_direction = table.Column<int>(type: "integer", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_metric_board_tile", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "metric_instrument",
                schema: "warp",
                columns: table => new
                {
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    meter = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    kind = table.Column<int>(type: "integer", nullable: false),
                    unit = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    description = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    bounds = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    tag_keys = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    first_seen_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    last_seen_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    collapsed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    collapsed_tags = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_metric_instrument", x => x.name);
                });

            migrationBuilder.CreateTable(
                name: "metric_point",
                schema: "warp",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    instrument = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    application = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    version = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    tags = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    tier = table.Column<int>(type: "integer", nullable: false),
                    bucket_start = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    count = table.Column<long>(type: "bigint", nullable: false),
                    sum = table.Column<double>(type: "double precision", nullable: false),
                    min = table.Column<double>(type: "double precision", nullable: true),
                    max = table.Column<double>(type: "double precision", nullable: true),
                    buckets = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    bounds = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    compacted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_metric_point", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "webhook_endpoint",
                schema: "warp",
                columns: table => new
                {
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    state = table.Column<int>(type: "integer", nullable: false),
                    failing_since = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    last_success_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    last_failure_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    next_probe_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    still_failing_notified_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_webhook_endpoint", x => x.name);
                });

            migrationBuilder.CreateIndex(
                name: "ix_webhook_delivery_dedupe_key",
                schema: "warp",
                table: "webhook_delivery",
                column: "dedupe_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_webhook_delivery_group_name_status_created_at",
                schema: "warp",
                table: "webhook_delivery",
                columns: new[] { "group_name", "status", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_rate_limit_bucket_updated_at",
                schema: "warp",
                table: "rate_limit_bucket",
                column: "updated_at");

            migrationBuilder.CreateIndex(
                name: "ix_job_current_state_schedule_time",
                schema: "warp",
                table: "job",
                columns: new[] { "current_state", "schedule_time" },
                filter: "\"current_state\" = 7");

            migrationBuilder.CreateIndex(
                name: "ix_job_expire_at",
                schema: "warp",
                table: "job",
                column: "expire_at",
                filter: "\"expire_at\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_job_kind_current_state_queue_schedule_time",
                schema: "warp",
                table: "job",
                columns: new[] { "kind", "current_state", "queue", "schedule_time" },
                filter: "\"current_state\" = 1");

            migrationBuilder.CreateIndex(
                name: "ix_job_parent_job_id_current_state",
                schema: "warp",
                table: "job",
                columns: new[] { "parent_job_id", "current_state" },
                filter: "\"parent_job_id\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_application_deploy_application_environment_version",
                schema: "warp",
                table: "application_deploy",
                columns: new[] { "application", "environment", "version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_application_deploy_application_first_seen_at",
                schema: "warp",
                table: "application_deploy",
                columns: new[] { "application", "first_seen_at" });

            migrationBuilder.CreateIndex(
                name: "ix_application_deploy_first_seen_at",
                schema: "warp",
                table: "application_deploy",
                column: "first_seen_at");

            migrationBuilder.CreateIndex(
                name: "ix_metric_annotation_instrument_starts_at",
                schema: "warp",
                table: "metric_annotation",
                columns: new[] { "instrument", "starts_at" });

            migrationBuilder.CreateIndex(
                name: "ix_metric_annotation_slo_definition_id",
                schema: "warp",
                table: "metric_annotation",
                column: "slo_definition_id");

            migrationBuilder.CreateIndex(
                name: "ix_metric_board_tile_board_id_position_id",
                schema: "warp",
                table: "metric_board_tile",
                columns: new[] { "board_id", "position", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_metric_point_instrument_tier_bucket_start",
                schema: "warp",
                table: "metric_point",
                columns: new[] { "instrument", "tier", "bucket_start" });

            migrationBuilder.CreateIndex(
                name: "ix_metric_point_tier_compacted_bucket_start",
                schema: "warp",
                table: "metric_point",
                columns: new[] { "tier", "compacted", "bucket_start" });

            migrationBuilder.CreateIndex(
                name: "ix_webhook_endpoint_state_next_probe_at",
                schema: "warp",
                table: "webhook_endpoint",
                columns: new[] { "state", "next_probe_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "application_deploy",
                schema: "warp");

            migrationBuilder.DropTable(
                name: "cluster_task",
                schema: "warp");

            migrationBuilder.DropTable(
                name: "metric_annotation",
                schema: "warp");

            migrationBuilder.DropTable(
                name: "metric_board",
                schema: "warp");

            migrationBuilder.DropTable(
                name: "metric_board_tile",
                schema: "warp");

            migrationBuilder.DropTable(
                name: "metric_instrument",
                schema: "warp");

            migrationBuilder.DropTable(
                name: "metric_point",
                schema: "warp");

            migrationBuilder.DropTable(
                name: "webhook_endpoint",
                schema: "warp");

            migrationBuilder.DropIndex(
                name: "ix_webhook_delivery_dedupe_key",
                schema: "warp",
                table: "webhook_delivery");

            migrationBuilder.DropIndex(
                name: "ix_webhook_delivery_group_name_status_created_at",
                schema: "warp",
                table: "webhook_delivery");

            migrationBuilder.DropIndex(
                name: "ix_rate_limit_bucket_updated_at",
                schema: "warp",
                table: "rate_limit_bucket");

            migrationBuilder.DropIndex(
                name: "ix_job_current_state_schedule_time",
                schema: "warp",
                table: "job");

            migrationBuilder.DropIndex(
                name: "ix_job_expire_at",
                schema: "warp",
                table: "job");

            migrationBuilder.DropIndex(
                name: "ix_job_kind_current_state_queue_schedule_time",
                schema: "warp",
                table: "job");

            migrationBuilder.DropIndex(
                name: "ix_job_parent_job_id_current_state",
                schema: "warp",
                table: "job");

            migrationBuilder.DropColumn(
                name: "dedupe_key",
                schema: "warp",
                table: "webhook_delivery");

            migrationBuilder.DropColumn(
                name: "last_attempt_at",
                schema: "warp",
                table: "webhook_delivery");

            migrationBuilder.DropColumn(
                name: "last_failure_reason",
                schema: "warp",
                table: "webhook_delivery");

            migrationBuilder.DropColumn(
                name: "last_status_code",
                schema: "warp",
                table: "webhook_delivery");

            migrationBuilder.DropColumn(
                name: "queue",
                schema: "warp",
                table: "webhook_delivery");

            migrationBuilder.DropColumn(
                name: "track_endpoint_health",
                schema: "warp",
                table: "webhook_delivery");

            migrationBuilder.DropColumn(
                name: "bad_values",
                schema: "warp",
                table: "slo_definition");

            migrationBuilder.DropColumn(
                name: "baseline_days",
                schema: "warp",
                table: "slo_definition");

            migrationBuilder.DropColumn(
                name: "comparison",
                schema: "warp",
                table: "slo_definition");

            migrationBuilder.DropColumn(
                name: "gauge_aggregate",
                schema: "warp",
                table: "slo_definition");

            migrationBuilder.DropColumn(
                name: "good_values",
                schema: "warp",
                table: "slo_definition");

            migrationBuilder.DropColumn(
                name: "ratio_tag",
                schema: "warp",
                table: "slo_definition");

            migrationBuilder.DropColumn(
                name: "secondary_metric",
                schema: "warp",
                table: "slo_definition");

            migrationBuilder.DropColumn(
                name: "secondary_tag_filter",
                schema: "warp",
                table: "slo_definition");

            migrationBuilder.DropColumn(
                name: "tag_filter",
                schema: "warp",
                table: "slo_definition");

            migrationBuilder.DropColumn(
                name: "task_name",
                schema: "warp",
                table: "server_log");

            migrationBuilder.DropColumn(
                name: "clock_offset_ms",
                schema: "warp",
                table: "server");

            migrationBuilder.DropColumn(
                name: "coordination_version",
                schema: "warp",
                table: "server");

            migrationBuilder.DropColumn(
                name: "final_state",
                schema: "warp",
                table: "recurring_job_log");

            migrationBuilder.DropColumn(
                name: "next_slot_utc",
                schema: "warp",
                table: "rate_limit_bucket");

            migrationBuilder.DropColumn(
                name: "run_id",
                schema: "warp",
                table: "job");

            migrationBuilder.CreateIndex(
                name: "ix_job_current_state_schedule_time",
                schema: "warp",
                table: "job",
                columns: new[] { "current_state", "schedule_time" });

            migrationBuilder.CreateIndex(
                name: "ix_job_expire_at",
                schema: "warp",
                table: "job",
                column: "expire_at");

            migrationBuilder.CreateIndex(
                name: "ix_job_kind_current_state_queue_schedule_time",
                schema: "warp",
                table: "job",
                columns: new[] { "kind", "current_state", "queue", "schedule_time" });

            migrationBuilder.CreateIndex(
                name: "ix_job_parent_job_id_current_state",
                schema: "warp",
                table: "job",
                columns: new[] { "parent_job_id", "current_state" });
        }
    }
}
