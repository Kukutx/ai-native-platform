using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AiNative.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261224142257_TenantDefaultCurrency : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "default_currency",
            table: "tenants",
            type: "character(3)",
            fixedLength: true,
            maxLength: 3,
            nullable: false,
            defaultValue: "CNY");

        // 手工或智能体填过的 RMB 换成标准代码，不再和 CNY 分成两种货币统计。
        foreach (var (table, column) in new[]
        {
            ("crm_deals", "currency"), ("erp_products", "currency"), ("erp_purchase_orders", "currency"), ("erp_sales_orders", "currency"),
            ("erp_stock_documents", "currency"), ("erp_stock_document_lines", "cost_currency"), ("analytics_reports", "currency"),
        })
        {
            migrationBuilder.Sql($"UPDATE {table} SET {column} = 'CNY' WHERE {column} = 'RMB';");
        }

        // 已有空间按自己用得最多的货币来，升级后经营分析和新记录不会突然换成人民币；还没有金额的空间是 CNY。
        migrationBuilder.Sql("""
            UPDATE tenants t SET default_currency = used.currency
            FROM (
                SELECT DISTINCT ON (tenant_id) tenant_id, currency
                FROM (
                    SELECT tenant_id, currency FROM crm_deals WHERE amount IS NOT NULL
                    UNION ALL SELECT tenant_id, currency FROM erp_products WHERE price IS NOT NULL OR cost IS NOT NULL
                    UNION ALL SELECT tenant_id, currency FROM erp_purchase_orders
                    UNION ALL SELECT tenant_id, currency FROM erp_sales_orders
                ) records
                GROUP BY tenant_id, currency
                ORDER BY tenant_id, count(*) DESC, currency = 'CNY' DESC, currency
            ) used
            WHERE used.tenant_id = t.id AND used.currency <> t.default_currency;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "default_currency",
            table: "tenants");
    }
}
