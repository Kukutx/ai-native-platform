using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AiNative.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261224140443_BusinessObjects : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<List<string>>(
            name: "restricted_to",
            table: "workflow_runs",
            type: "text[]",
            nullable: false,
            defaultValueSql: "'{}'::text[]");

        migrationBuilder.AddColumn<List<string>>(
            name: "restricted_to",
            table: "heartbeat_runs",
            type: "text[]",
            nullable: false,
            defaultValueSql: "'{}'::text[]");

        migrationBuilder.AddColumn<List<string>>(
            name: "restricted_to",
            table: "conversations",
            type: "text[]",
            nullable: false,
            defaultValueSql: "'{}'::text[]");

        migrationBuilder.AddColumn<List<string>>(
            name: "restricted_to",
            table: "approvals",
            type: "text[]",
            nullable: false,
            defaultValueSql: "'{}'::text[]");

        migrationBuilder.CreateTable(
            name: "object_definitions",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                name = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                icon = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                title_label = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                number_prefix = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                restricted = table.Column<bool>(type: "boolean", nullable: false),
                position = table.Column<int>(type: "integer", nullable: false),
                fields = table.Column<string>(type: "jsonb", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_object_definitions", x => x.id);
                table.ForeignKey(
                    name: "fk_object_definitions_tenants_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "tenants",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "retired_object_keys",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_retired_object_keys", x => x.id);
                table.ForeignKey(
                    name: "fk_retired_object_keys_tenants_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "tenants",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "object_records",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                object_id = table.Column<Guid>(type: "uuid", nullable: false),
                title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                field_values = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                search_text = table.Column<string>(type: "text", nullable: false),
                created_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                created_by_kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_object_records", x => x.id);
                table.ForeignKey(
                    name: "fk_object_records_object_definitions_object_id",
                    column: x => x.object_id,
                    principalTable: "object_definitions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_object_records_tenants_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "tenants",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_object_definitions_tenant_id_key",
            table: "object_definitions",
            columns: new[] { "tenant_id", "key" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_object_records_field_values",
            table: "object_records",
            column: "field_values")
            .Annotation("Npgsql:IndexMethod", "gin")
            .Annotation("Npgsql:IndexOperators", new[] { "jsonb_path_ops" });

        migrationBuilder.CreateIndex(
            name: "ix_object_records_object_id_created_at",
            table: "object_records",
            columns: new[] { "object_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_object_records_search_text",
            table: "object_records",
            column: "search_text")
            .Annotation("Npgsql:IndexMethod", "gin")
            .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

        migrationBuilder.CreateIndex(
            name: "ix_object_records_tenant_id",
            table: "object_records",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "ix_retired_object_keys_tenant_id_key",
            table: "retired_object_keys",
            columns: new[] { "tenant_id", "key" },
            unique: true);

        // 已有空间的内置角色、首席助理和一般智能体补上新模块的权限，和新空间一致；自建角色由管理员决定。
        migrationBuilder.Sql("""
            UPDATE roles SET features = features || ARRAY['objects.view', 'objects.manage']
            WHERE key = 'member' AND is_system AND NOT features && ARRAY['objects.view'];
            UPDATE roles SET features = features || ARRAY['objects.view']
            WHERE key = 'viewer' AND is_system AND NOT features && ARRAY['objects.view'];
            UPDATE agents SET permissions = permissions || ARRAY['objects.view', 'objects.manage', 'objects.configure']
            WHERE status <> 'Terminated' AND permissions && ARRAY['agents.manage'] AND NOT permissions && ARRAY['objects.view'];
            UPDATE agents SET permissions = permissions || ARRAY['objects.view']
            WHERE status <> 'Terminated' AND permissions && ARRAY['tasks.view'] AND NOT permissions && ARRAY['objects.view'];
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "object_records");

        migrationBuilder.DropTable(
            name: "retired_object_keys");

        migrationBuilder.DropTable(
            name: "object_definitions");

        migrationBuilder.DropColumn(
            name: "restricted_to",
            table: "workflow_runs");

        migrationBuilder.DropColumn(
            name: "restricted_to",
            table: "heartbeat_runs");

        migrationBuilder.DropColumn(
            name: "restricted_to",
            table: "conversations");

        migrationBuilder.DropColumn(
            name: "restricted_to",
            table: "approvals");
    }
}
