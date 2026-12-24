using System.Net;
using System.Net.Http.Json;
using AiNative.Application.Common;
using AiNative.Contracts.Actions;
using AiNative.Contracts.Analytics;
using AiNative.Contracts.Auth;
using AiNative.Contracts.Chat;
using AiNative.Contracts.Crm;
using AiNative.Contracts.Erp;
using AiNative.Contracts.Platform;
using AiNative.IntegrationTests.Infrastructure;
using AwesomeAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace AiNative.IntegrationTests;

public sealed class TenantCurrencyTests(PostgresFixture postgres) : IntegrationTest(postgres)
{
    [Fact]
    public async Task New_records_without_a_currency_use_the_default_of_the_space()
    {
        using var client = Client((await RegisterAsync()).AccessToken);
        (await GetAsync<SessionDto>(client, "/api/auth/session")).Tenant.DefaultCurrency.Should().Be("CNY");
        var before = await PostAsync<CrmDealDto>(client, "/api/crm/deals", new SaveCrmDealRequest { Title = "改之前", Amount = 100 });
        before.Currency.Should().Be("CNY");
        (await SettingsAsync(client, "eur")).DefaultCurrency.Should().Be("EUR");
        (await GetAsync<SessionDto>(client, "/api/auth/session")).Tenant.DefaultCurrency.Should().Be("EUR");

        // 界面和接口：商机、产品、采购单、销售单。
        var deal = await PostAsync<CrmDealDto>(client, "/api/crm/deals", new SaveCrmDealRequest { Title = "设备采购", Amount = 5000 });
        deal.Currency.Should().Be("EUR");
        var product = await PostAsync<ErpProductDto>(client, "/api/erp/products", new SaveErpProductRequest { Sku = "W-1", Name = "扳手", Price = 10, Cost = 6 });
        product.Currency.Should().Be("EUR");
        var supplier = await PostAsync<CrmCompanyDto>(client, "/api/crm/companies", new SaveCrmCompanyRequest { Name = "五金厂" });
        ErpOrderLineRequest[] lines = [new() { ProductId = product.Id, Quantity = 2, UnitPrice = 6 }];
        (await PostAsync<ErpPurchaseOrderDto>(client, "/api/erp/purchase-orders", new SaveErpPurchaseOrderRequest { SupplierId = supplier.Id, Lines = lines })).Currency.Should().Be("EUR");
        (await PostAsync<ErpSalesOrderDto>(client, "/api/erp/sales-orders", new SaveErpSalesOrderRequest { CompanyId = supplier.Id, Lines = lines })).Currency.Should().Be("EUR");

        // 从商机开单跟着商机走，不看默认货币。
        (await PostAsync<ErpSalesOrderDto>(client, "/api/erp/sales-orders", new SaveErpSalesOrderRequest { CompanyId = supplier.Id, DealId = before.Id, Lines = lines })).Currency.Should().Be("CNY");

        // 已有的记录不跟着变；修改时没有带货币就保持原样，不会变成新的默认货币。
        (await PutAsync<CrmDealDto>(client, $"/api/crm/deals/{before.Id}", new SaveCrmDealRequest { Title = "改之后", Amount = 120 })).Currency.Should().Be("CNY");
        (await PutAsync<CrmDealDto>(client, $"/api/crm/deals/{deal.Id}", new SaveCrmDealRequest { Title = "设备采购", Amount = 5000, Currency = "usd" })).Currency.Should().Be("USD");
        (await PutAsync<CrmDealDto>(client, $"/api/crm/deals/{deal.Id}", new SaveCrmDealRequest { Title = "设备采购", Amount = 5000, Currency = "RMB" })).Currency.Should().Be("CNY", "口头说法换成标准代码");
    }

    [Fact]
    public async Task Changing_a_record_without_naming_a_currency_keeps_its_own()
    {
        using var client = Client((await RegisterAsync()).AccessToken);
        await SettingsAsync(client, "EUR");
        var product = await PostAsync<ErpProductDto>(client, "/api/erp/products", new SaveErpProductRequest { Sku = "W-1", Name = "扳手", Price = 10, Currency = "USD" });
        (await PutAsync<ErpProductDto>(client, $"/api/erp/products/{product.Id}", new SaveErpProductRequest { Sku = "W-1", Name = "活动扳手", Price = 11 })).Currency.Should().Be("USD");

        var company = await PostAsync<CrmCompanyDto>(client, "/api/crm/companies", new SaveCrmCompanyRequest { Name = "五金厂" });
        ErpOrderLineRequest[] lines = [new() { ProductId = product.Id, Quantity = 2, UnitPrice = 100 }];
        var purchase = await PostAsync<ErpPurchaseOrderDto>(client, "/api/erp/purchase-orders", new SaveErpPurchaseOrderRequest { SupplierId = company.Id, Lines = lines, Currency = "USD" });
        (await PutAsync<ErpPurchaseOrderDto>(client, $"/api/erp/purchase-orders/{purchase.Id}", new SaveErpPurchaseOrderRequest { SupplierId = company.Id, Lines = lines, Note = "加急" })).Currency.Should().Be("USD");

        // 销售单关联了别的货币的商机时也一样：200 美元不会因为改了备注变成 200 人民币。
        var deal = await PostAsync<CrmDealDto>(client, "/api/crm/deals", new SaveCrmDealRequest { Title = "年度采购", Amount = 5000, Currency = "CNY", CompanyId = company.Id });
        var sale = await PostAsync<ErpSalesOrderDto>(client, "/api/erp/sales-orders", new SaveErpSalesOrderRequest { DealId = deal.Id, Lines = lines, Currency = "USD" });
        var edited = await PutAsync<ErpSalesOrderDto>(client, $"/api/erp/sales-orders/{sale.Id}", new SaveErpSalesOrderRequest { DealId = deal.Id, Lines = lines, Note = "加急" });
        (edited.Currency, edited.Total).Should().Be(("USD", 200m));
    }

    [Fact]
    public async Task Agents_and_automations_get_the_default_currency_too_and_the_model_is_told_which_one_it_is()
    {
        using var client = Client((await RegisterAsync()).AccessToken);
        await SettingsAsync(client, "EUR");
        // 同一个数据库里的另一个空间用别的默认货币，互不影响。
        using var other = Client((await RegisterAsync("other@example.com", "别的空间")).AccessToken);
        await SettingsAsync(other, "JPY");
        (await PostAsync<CrmDealDto>(other, "/api/crm/deals", new SaveCrmDealRequest { Title = "乙" })).Currency.Should().Be("JPY");

        var company = await PostAsync<CrmCompanyDto>(client, "/api/crm/companies", new SaveCrmCompanyRequest { Name = "五金厂" });
        async Task<string?> CurrencyAsync(string action, object input)
        {
            var response = await PostAsync<InvokeActionResponse>(client, $"/api/actions/{action}/invoke", input);
            response.Status.Should().Be("succeeded", response.Error);
            return response.Output!.Value.GetProperty("currency").GetString();
        }

        (await CurrencyAsync("erp.create_product", new { sku = "W-2", name = "螺丝刀", price = 5 })).Should().Be("EUR");
        (await CurrencyAsync("crm.create_deal", new { title = "维保", amount = 800 })).Should().Be("EUR");
        (await CurrencyAsync("erp.create_sales_order", new { companyId = company.Id, lines = new[] { new { sku = "W-2", quantity = 1, unitPrice = 5 } } })).Should().Be("EUR");
        (await CurrencyAsync("erp.create_purchase_order", new { supplierId = company.Id, lines = new[] { new { sku = "W-2", quantity = 1, unitPrice = 5 } } })).Should().Be("EUR");

        string? sent = null;
        Factory.Script.Handler = (messages, _) =>
        {
            sent = messages[^1].Text;
            return Task.FromResult(ScriptedModel.Reply("好的"));
        };
        var conversation = await PostAsync<ConversationDto>(client, "/api/conversations", new CreateConversationRequest());
        await client.PostAsJsonAsync($"/api/conversations/{conversation.Id}/messages", new { text = "记一笔 5000 的商机" }, PlatformJson.Options, Ct);
        sent.Should().Contain("默认货币：EUR").And.EndWith("记一笔 5000 的商机");
    }

    [Fact]
    public async Task Goods_returned_after_the_product_changed_its_currency_do_not_bring_the_old_cost_back()
    {
        using var client = Client((await RegisterAsync()).AccessToken);
        var product = await PostAsync<ErpProductDto>(client, "/api/erp/products", new SaveErpProductRequest { Sku = "W-1", Name = "扳手", Price = 100, Cost = 60 });
        await PostAsync<ErpStockLevelDto>(client, "/api/erp/stock/adjust", new AdjustErpStockRequest { ProductId = product.Id, Quantity = 1, Note = "期初" });
        var customer = await PostAsync<CrmCompanyDto>(client, "/api/crm/companies", new SaveCrmCompanyRequest { Name = "五金店" });
        var sale = await PostAsync<ErpSalesOrderDto>(client, "/api/erp/sales-orders", new SaveErpSalesOrderRequest { CompanyId = customer.Id, Lines = [new() { ProductId = product.Id, Quantity = 1 }] });
        await PostAsync<ErpSalesOrderDto>(client, $"/api/erp/sales-orders/{sale.Id}/confirm", new { });
        await PostAsync<ErpSalesOrderDto>(client, $"/api/erp/sales-orders/{sale.Id}/ship", new { });

        // 卖完以后产品改用欧元，成本 8 欧元；退回来的一件按 8 欧元入库，不是 60 欧元。
        await PutAsync<ErpProductDto>(client, $"/api/erp/products/{product.Id}", new SaveErpProductRequest { Sku = "W-1", Name = "扳手", Price = 13, Cost = 8, Currency = "EUR" });
        await PostAsync<ErpSalesOrderDto>(client, $"/api/erp/sales-orders/{sale.Id}/returns", new ErpReturnRequest { Lines = [new() { ProductId = product.Id, Quantity = 1 }] });
        (await GetAsync<ErpProductDetailDto>(client, $"/api/erp/products/{product.Id}")).Levels.Single(l => l.OnHand == 1).AverageCost.Should().Be(8);
    }

    [Fact]
    public async Task Analytics_shows_the_default_currency_first_even_when_another_one_is_larger()
    {
        using var client = Client((await RegisterAsync()).AccessToken);
        await SettingsAsync(client, "EUR");
        const string query = "/api/analytics/query?metric=crm.deals_won&range=last_30_days";

        // 还没有数据时按默认货币显示 0，不是人民币。
        (await GetAsync<MetricResultDto>(client, query)).Currency.Should().Be("EUR");

        var won = (await GetAsync<List<CrmStageDto>>(client, "/api/crm/stages")).Single(s => s.Name == "赢单").Id;
        await PostAsync<CrmDealDto>(client, "/api/crm/deals", new SaveCrmDealRequest { Title = "大单", Amount = 90_000, Currency = "JPY", StageId = won });
        (await GetAsync<MetricResultDto>(client, query)).Currency.Should().Be("JPY");
        await PostAsync<CrmDealDto>(client, "/api/crm/deals", new SaveCrmDealRequest { Title = "小单", Amount = 800, StageId = won });
        var both = await GetAsync<MetricResultDto>(client, query);
        (both.Currency, both.Total).Should().Be(("EUR", 800m));
        both.Currencies.Should().Equal("EUR", "JPY");
    }

    [Fact]
    public async Task The_default_currency_is_checked_and_an_older_client_does_not_reset_it()
    {
        using var client = Client((await RegisterAsync()).AccessToken);
        foreach (var wrong in new[] { "人民币", "EURO", "E1R" })
        {
            var invalid = await client.PutAsJsonAsync("/api/tenant/settings", new UpdateTenantSettingsRequest { Name = "甲", TimeZone = "UTC", DefaultCurrency = wrong }, PlatformJson.Options, Ct);
            invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest, wrong);
        }

        await SettingsAsync(client, "EUR");
        (await PutAsync<TenantSettingsDto>(client, "/api/tenant/settings", new { name = "乙", timeZone = "UTC" })).DefaultCurrency.Should().Be("EUR");
        (await client.PostAsJsonAsync("/api/crm/deals", new SaveCrmDealRequest { Title = "甲", Currency = "欧元" }, PlatformJson.Options, Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task New_spaces_start_with_the_currency_of_the_deployment()
    {
        await using var app = Factory.WithWebHostBuilder(builder => builder.UseSetting("Auth:DefaultCurrency", "eur"));
        using var anonymous = app.CreateClient();
        var response = await anonymous.PostAsJsonAsync("/api/auth/register", new RegisterRequest { Email = "eu@example.com", Password = "Passw0rd!x", DisplayName = "欧", TenantName = "欧洲分部" }, PlatformJson.Options, Ct);
        response.EnsureSuccessStatusCode();
        (await response.Content.ReadFromJsonAsync<AuthResponse>(PlatformJson.Options, Ct))!.Session.Tenant.DefaultCurrency.Should().Be("EUR");

        await using var broken = Factory.WithWebHostBuilder(builder => builder.UseSetting("Auth:DefaultCurrency", "euro"));
        broken.Invoking(b => b.CreateClient()).Should().Throw<Exception>("写错的货币在启动时就报错，不等到有人注册");
    }

    private static Task<TenantSettingsDto> SettingsAsync(HttpClient client, string currency)
        => PutAsync<TenantSettingsDto>(client, "/api/tenant/settings", new UpdateTenantSettingsRequest { Name = "测试空间", TimeZone = "UTC", DefaultCurrency = currency });
}
