using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AiNative.Application.Common;
using AiNative.Contracts.Actions;
using AiNative.Contracts.Agents;
using AiNative.Contracts.Auth;
using AiNative.Contracts.Common;
using AiNative.Contracts.Crm;
using AiNative.Contracts.Objects;
using AiNative.Contracts.Platform;
using AiNative.Contracts.Workflows;
using AiNative.Domain.Common;
using AiNative.Domain.Workflows;
using AiNative.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace AiNative.IntegrationTests;

public sealed class BusinessObjectTests(PostgresFixture postgres) : IntegrationTest(postgres)
{
    private const string Definitions = "/api/objects/definitions";

    [Fact]
    public async Task Definitions_are_validated_and_changes_clean_up_the_records()
    {
        using var client = Client((await RegisterAsync()).AccessToken);
        var equipment = await PostAsync<ObjectDefinitionDto>(client, Definitions, Equipment());
        equipment.CanManage.Should().BeTrue();
        equipment.Fields.Select(f => f.Key).Should().Equal("code", "category", "tags", "daily_rate", "bought_on", "insured", "note");

        (await Problem(client.PostAsJsonAsync(Definitions, Equipment(), PlatformJson.Options, Ct))).Should().Be((409, "object.key_taken"));
        var invalid = await client.PostAsJsonAsync(Definitions, new SaveObjectDefinitionRequest
        {
            Key = "Bad Key",
            Name = " ",
            NumberPrefix = "zl",
            Fields =
            [
                Field("title", "标题", CustomFieldType.Text),
                Field("level", "等级", CustomFieldType.Select),
                Field("level", "等级", CustomFieldType.Text),
                Field("flag", "标记", CustomFieldType.Checkbox) with { Required = true },
                Field("customer", "客户", CustomFieldType.Link),
            ],
        }, PlatformJson.Options, Ct);
        (await ErrorsAsync(invalid)).Keys.Should().BeEquivalentTo(
            ["key", "name", "numberPrefix", "fields[0].key", "fields[1].options", "fields[2].key", "fields[2].label", "fields[3].required", "fields[4].linkTarget"]);
        (await ErrorsAsync(await client.PostAsJsonAsync(Definitions, new SaveObjectDefinitionRequest
        {
            Key = "visit",
            Name = "拜访",
            Fields = [Field("target", "对象", CustomFieldType.Link) with { LinkTarget = "object.nothing" }],
        }, PlatformJson.Options, Ct))).Should().ContainKey("fields[0].linkTarget");

        var record = await PostAsync<ObjectRecordDto>(client, "/api/objects/equipment/records", Record("塔吊 A", new { code = "TD-1", category = "起重", tags = new[] { "进口", "自有" }, daily_rate = 800, note = "北门仓库" }));
        (await SearchAsync(client, "equipment", new QueryObjectRecordsRequest { Search = "北门" })).Total.Should().Be(1);

        // 标识、类型和关联目标创建后不能改。
        (await ErrorsAsync(await client.PutAsJsonAsync($"{Definitions}/{equipment.Id}", Equipment() with { Key = "machine" }, PlatformJson.Options, Ct))).Should().ContainKey("key");
        var retyped = Equipment() with { Fields = [.. Equipment().Fields.Select(f => f.Key == "code" ? f with { Type = CustomFieldType.Number } : f)] };
        (await ErrorsAsync(await client.PutAsJsonAsync($"{Definitions}/{equipment.Id}", retyped, PlatformJson.Options, Ct))).Should().ContainKey("fields[0].type");

        // 去掉两个选项、删除备注字段：记录里的值和能搜到的文字一起清掉，记录的编辑时间不变。
        var trimmed = Equipment() with
        {
            ExpectedUpdatedAt = equipment.UpdatedAt,
            Fields =
            [
                .. Equipment().Fields.Where(f => f.Key != "note").Select(f => f.Key switch
                {
                    "category" => f with { Options = ["土方"] },
                    "tags" => f with { Options = ["自有", "租入"] },
                    _ => f,
                }),
            ],
        };
        var saved = await PutAsync<ObjectDefinitionDto>(client, $"{Definitions}/{equipment.Id}", trimmed);
        var cleaned = await GetAsync<ObjectRecordDto>(client, $"/api/objects/equipment/records/{record.Id}");
        Raw(cleaned.Values).Should().BeEquivalentTo(new Dictionary<string, string> { ["code"] = "\"TD-1\"", ["tags"] = "[\"自有\"]", ["daily_rate"] = "800" });
        cleaned.UpdatedAt.Should().BeCloseTo(record.UpdatedAt, TimeSpan.FromMilliseconds(1));
        (await SearchAsync(client, "equipment", new QueryObjectRecordsRequest { Search = "北门" })).Total.Should().Be(0);
        (await SearchAsync(client, "equipment", new QueryObjectRecordsRequest { Search = "进口" })).Total.Should().Be(0);
        (await SearchAsync(client, "equipment", new QueryObjectRecordsRequest { Search = "自有" })).Total.Should().Be(1);
        (await WithDbAsync(db => db.ObjectRecords.IgnoreQueryFilters().Select(r => r.SearchText).SingleAsync(Ct))).Should().Be("塔吊 A\nTD-1\n自有\n800");

        // 别人改过以后，拿着旧版本保存会被拦下。
        (await Problem(client.PutAsJsonAsync($"{Definitions}/{equipment.Id}", trimmed, PlatformJson.Options, Ct))).Should().Be((409, "object.modified"));
        (await PutAsync<ObjectDefinitionDto>(client, $"{Definitions}/{equipment.Id}", trimmed with { ExpectedUpdatedAt = saved.UpdatedAt })).UpdatedAt.Should().BeAfter(saved.UpdatedAt);
    }

    [Fact]
    public async Task Records_validate_values_number_themselves_and_detect_conflicting_edits()
    {
        using var client = Client((await RegisterAsync()).AccessToken);
        await PostAsync<ObjectDefinitionDto>(client, Definitions, Equipment());
        await PostAsync<ObjectDefinitionDto>(client, Definitions, new SaveObjectDefinitionRequest
        {
            Key = "rental",
            Name = "租赁单",
            TitleLabel = "单号",
            NumberPrefix = "ZL",
            Fields =
            [
                Field("equipment", "设备", CustomFieldType.Link) with { LinkTarget = "object.equipment", Required = true },
                Field("customer", "客户", CustomFieldType.Link) with { LinkTarget = "crm_company" },
                Field("handler", "经办人", CustomFieldType.Link) with { LinkTarget = "member" },
            ],
        });

        var invalid = await client.PostAsJsonAsync("/api/objects/equipment/records", Record("塔吊", new { category = "飞行", daily_rate = "很贵", bought_on = "昨天", unknown = 1 }), PlatformJson.Options, Ct);
        (await ErrorsAsync(invalid)).Keys.Should().BeEquivalentTo(["values.code", "values.category", "values.daily_rate", "values.bought_on", "values.unknown"]);
        (await ErrorsAsync(await client.PostAsJsonAsync("/api/objects/equipment/records", Record(" ", new { code = "x" }), PlatformJson.Options, Ct))).Should().ContainKey("title");

        var crane = await PostAsync<ObjectRecordDto>(client, "/api/objects/equipment/records", Record(" 塔吊 A ", new { code = " TD-1 ", category = "起重", tags = "进口、自有", daily_rate = "1,200.5", bought_on = "2025/3/5", insured = "是", note = "第一行\n第二行" }));
        crane.Title.Should().Be("塔吊 A");
        Raw(crane.Values).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["code"] = "\"TD-1\"",
            ["category"] = "\"起重\"",
            ["tags"] = "[\"进口\",\"自有\"]",
            ["daily_rate"] = "1200.5",
            ["bought_on"] = "\"2025-03-05\"",
            ["insured"] = "true",
            ["note"] = "\"第一行\\n第二行\"",
        });

        var company = await PostAsync<CrmCompanyDto>(client, "/api/crm/companies", new SaveCrmCompanyRequest { Name = "星火建设" });
        var member = (await GetAsync<List<MemberDto>>(client, "/api/members")).Single();
        var first = await PostAsync<ObjectRecordDto>(client, "/api/objects/rental/records", Record("", new { equipment = crane.Id, customer = company.Id, handler = member.UserId }));
        first.Title.Should().Be("ZL-0001");
        first.Links.Should().BeEquivalentTo(new Dictionary<string, ObjectLinkDto>
        {
            ["equipment"] = new("object.equipment", crane.Id, "塔吊 A", ObjectLinkStatus.Found),
            ["customer"] = new("crm_company", company.Id, "星火建设", ObjectLinkStatus.Found),
            ["handler"] = new("member", member.UserId, member.DisplayName, ObjectLinkStatus.Found),
        });
        (await PostAsync<ObjectRecordDto>(client, "/api/objects/rental/records", Record("", new { equipment = crane.Id }))).Title.Should().Be("ZL-0002");
        (await PostAsync<ObjectRecordDto>(client, "/api/objects/rental/records", Record("补录的旧单", new { equipment = crane.Id }))).Title.Should().Be("补录的旧单");
        (await ErrorsAsync(await client.PostAsJsonAsync("/api/objects/rental/records", Record("", new { equipment = Guid.NewGuid() }), PlatformJson.Options, Ct))).Should().ContainKey("values.equipment");
        (await ErrorsAsync(await client.PostAsJsonAsync("/api/objects/rental/records", Record("", new { equipment = company.Id }), PlatformJson.Options, Ct))).Should().ContainKey("values.equipment", "关联的 ID 属于另一类记录");

        // 整体替换；拿着旧版本保存会被拦下，标题留空时保留原来的编号。
        var edited = await PutAsync<ObjectRecordDto>(client, $"/api/objects/rental/records/{first.Id}", Record("", new { equipment = crane.Id }) with { ExpectedUpdatedAt = first.UpdatedAt });
        edited.Title.Should().Be("ZL-0001");
        edited.Values.Keys.Should().BeEquivalentTo(["equipment"]);
        (await Problem(client.PutAsJsonAsync($"/api/objects/rental/records/{first.Id}", Record("", new { equipment = crane.Id }) with { ExpectedUpdatedAt = first.UpdatedAt }, PlatformJson.Options, Ct)))
            .Should().Be((409, "object_record.modified"));

        // 一条记录只能从它自己的对象下面打开。
        (await client.GetAsync(new Uri($"/api/objects/equipment/records/{first.Id}", UriKind.Relative), Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // 被关联的记录删掉以后，关联显示为已失效，仍然可以编辑其他字段。
        var backlinks = await GetAsync<List<ObjectBacklinkDto>>(client, $"/api/objects/backlinks?target=object.equipment&id={crane.Id}");
        backlinks.Should().ContainSingle().Which.Total.Should().Be(3);
        backlinks[0].Records.Select(r => r.Title).Should().Equal("补录的旧单", "ZL-0002", "ZL-0001");
        (await Problem(client.DeleteAsync(new Uri($"{Definitions}/{(await DefinitionAsync(client, "equipment")).Id}", UriKind.Relative), Ct))).Should().Be((409, "object.linked"));
        (await client.DeleteAsync(new Uri($"/api/objects/equipment/records/{crane.Id}", UriKind.Relative), Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var orphan = await GetAsync<ObjectRecordDto>(client, $"/api/objects/rental/records/{first.Id}");
        orphan.Links["equipment"].Should().Be(new ObjectLinkDto("object.equipment", crane.Id, null, ObjectLinkStatus.Missing));
        await PutAsync<ObjectRecordDto>(client, $"/api/objects/rental/records/{first.Id}", Record("改了名字", new { equipment = crane.Id }));

        // 删除对象连同全部记录。
        (await client.DeleteAsync(new Uri($"{Definitions}/{(await DefinitionAsync(client, "rental")).Id}", UriKind.Relative), Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await WithDbAsync(db => db.ObjectRecords.IgnoreQueryFilters().CountAsync(Ct))).Should().Be(0);
    }

    [Fact]
    public async Task Records_can_be_filtered_and_sorted_by_any_field()
    {
        using var client = Client((await RegisterAsync()).AccessToken);
        await PostAsync<ObjectDefinitionDto>(client, Definitions, Equipment());
        await PostAsync<ObjectRecordDto>(client, "/api/objects/equipment/records", Record("甲", new { code = "A_1", category = "起重", tags = new[] { "进口", "自有" }, daily_rate = 90, bought_on = "2024-01-02", insured = true }));
        await PostAsync<ObjectRecordDto>(client, "/api/objects/equipment/records", Record("乙", new { code = "B%2", category = "土方", tags = new[] { "自有" }, daily_rate = 1000, bought_on = "2025-06-01" }));
        await PostAsync<ObjectRecordDto>(client, "/api/objects/equipment/records", Record("丙", new { code = "C-3", daily_rate = -5.5 }));

        async Task<List<string>> Titles(params ObjectRecordFilter[] filters)
            => [.. (await SearchAsync(client, "equipment", new QueryObjectRecordsRequest { Filters = filters, SortBy = "created_at", Descending = false })).Items.Select(r => r.Title)];

        (await Titles(Filter("category", ObjectFilterOperator.Equals, "起重"))).Should().Equal("甲");
        (await Titles(Filter("category", ObjectFilterOperator.NotEquals, "起重"))).Should().Equal("乙", "丙");
        (await Titles(Filter("tags", ObjectFilterOperator.Contains, new[] { "自有" }))).Should().Equal("甲", "乙");
        (await Titles(Filter("tags", ObjectFilterOperator.Contains, "进口、自有"))).Should().Equal("甲");
        (await Titles(Filter("daily_rate", ObjectFilterOperator.AtLeast, 90))).Should().Equal("甲", "乙");
        (await Titles(Filter("daily_rate", ObjectFilterOperator.AtMost, "90"), Filter("daily_rate", ObjectFilterOperator.AtLeast, 0))).Should().Equal("甲");
        (await Titles(Filter("daily_rate", ObjectFilterOperator.Equals, 1000.0))).Should().Equal("乙");
        (await Titles(Filter("bought_on", ObjectFilterOperator.AtLeast, "2024/12/31"))).Should().Equal("乙");
        (await Titles(Filter("insured", ObjectFilterOperator.Equals, true))).Should().Equal("甲");
        (await Titles(Filter("insured", ObjectFilterOperator.Equals, false))).Should().Equal("乙", "丙");
        (await Titles(Filter("insured", ObjectFilterOperator.NotEquals, true))).Should().Equal("乙", "丙");
        (await Titles(Filter("category", ObjectFilterOperator.Empty))).Should().Equal("丙");
        (await Titles(Filter("category", ObjectFilterOperator.NotEmpty))).Should().Equal("甲", "乙");
        // % 和 _ 按字面匹配，不当通配符；关键字里的引号也只是文字。
        (await Titles(Filter("code", ObjectFilterOperator.Contains, "%"))).Should().Equal("乙");
        (await Titles(Filter("code", ObjectFilterOperator.Contains, "a_"))).Should().Equal("甲");
        (await SearchAsync(client, "equipment", new QueryObjectRecordsRequest { Search = "_1" })).Items.Select(r => r.Title).Should().Equal("甲");
        (await SearchAsync(client, "equipment", new QueryObjectRecordsRequest { Search = "' OR 1=1 --" })).Total.Should().Be(0);

        async Task<List<string>> Sorted(string by, bool descending)
            => [.. (await SearchAsync(client, "equipment", new QueryObjectRecordsRequest { SortBy = by, Descending = descending })).Items.Select(r => r.Title)];

        (await Sorted("daily_rate", false)).Should().Equal("丙", "甲", "乙");
        (await Sorted("daily_rate", true)).Should().Equal("乙", "甲", "丙");
        // 没填的总在最后。
        (await Sorted("bought_on", false)).Should().Equal("甲", "乙", "丙");
        (await Sorted("bought_on", true)).Should().Equal("乙", "甲", "丙");
        (await SearchAsync(client, "equipment", new QueryObjectRecordsRequest())).Items.Select(r => r.Title).Should().Equal("丙", "乙", "甲");

        var second = await SearchAsync(client, "equipment", new QueryObjectRecordsRequest { SortBy = "daily_rate", Descending = false, Page = 2, PageSize = 2 });
        second.Total.Should().Be(3);
        second.Items.Select(r => r.Title).Should().Equal("乙");

        var wrong = await client.PostAsJsonAsync("/api/objects/equipment/records/query", new QueryObjectRecordsRequest
        {
            Filters =
            [
                Filter("code' = '' OR 1=1 --", ObjectFilterOperator.Equals, "x"), Filter("code", ObjectFilterOperator.AtLeast, "x"),
                Filter("daily_rate", ObjectFilterOperator.Equals, "很多"), Filter("category", ObjectFilterOperator.Equals), Filter("tags", ObjectFilterOperator.Equals, "自有"),
            ],
        }, PlatformJson.Options, Ct);
        (await ErrorsAsync(wrong)).Keys.Should().BeEquivalentTo(["filters[0].field", "filters[1].operator", "filters[2].value", "filters[3].value", "filters[4].operator"]);
        (await ErrorsAsync(await client.PostAsJsonAsync("/api/objects/equipment/records/query", new QueryObjectRecordsRequest { SortBy = "title; DROP TABLE object_records" }, PlatformJson.Options, Ct)))
            .Should().ContainKey("sortBy");
    }

    [Fact]
    public async Task Restricted_objects_are_invisible_without_their_own_permission()
    {
        using var owner = Client((await RegisterAsync()).AccessToken);
        await PostAsync<ObjectDefinitionDto>(owner, Definitions, Equipment());
        var salary = await PostAsync<ObjectDefinitionDto>(owner, Definitions, new SaveObjectDefinitionRequest
        {
            Key = "salary",
            Name = "薪资",
            Restricted = true,
            Fields = [Field("person", "成员", CustomFieldType.Link) with { LinkTarget = "member" }, Field("amount", "金额", CustomFieldType.Number)],
        });
        var ownerId = (await GetAsync<List<MemberDto>>(owner, "/api/members")).Single().UserId;
        var secret = await PostAsync<ObjectRecordDto>(owner, "/api/objects/salary/records", Record("十二月", new { person = ownerId, amount = 9000 }));
        await PostAsync<ObjectDefinitionDto>(owner, Definitions, new SaveObjectDefinitionRequest
        {
            Key = "voucher",
            Name = "凭证",
            Fields = [Field("salary", "对应薪资", CustomFieldType.Link) with { LinkTarget = "object.salary" }, Field("memo", "摘要", CustomFieldType.Text)],
        });
        var voucher = await PostAsync<ObjectRecordDto>(owner, "/api/objects/voucher/records", Record("凭证 1", new { salary = secret.Id }));

        // 权限清单里多出这个对象自己的两项，只给看得到它的人看。
        (await GetAsync<List<ModuleDto>>(owner, "/api/modules")).Single(m => m.Key == "objects").Features.Select(f => f.Key).Should().Contain(["objects.view.salary", "objects.manage.salary"]);
        var roles = await GetAsync<List<RoleDto>>(owner, "/api/roles");
        var reader = await PostAsync<RoleDto>(owner, "/api/roles", new SaveRoleRequest { Key = "payroll_reader", Name = "薪资查看", Features = ["objects.view", "objects.manage", "objects.view.salary", "platform.members.view"] });
        var designer = await PostAsync<RoleDto>(owner, "/api/roles", new SaveRoleRequest { Key = "designer", Name = "对象设计", Features = ["objects.view", "objects.manage", "objects.configure", "platform.members.view"] });
        using var member = Client(await AddMemberAsync(owner, "member@example.com", roles.Single(r => r.Key == "member").Id));
        using var payroll = Client(await AddMemberAsync(owner, "payroll@example.com", reader.Id));
        using var configurator = Client(await AddMemberAsync(owner, "designer@example.com", designer.Id));

        foreach (var outsider in new[] { member, configurator })
        {
            (await GetAsync<List<ObjectDefinitionDto>>(outsider, Definitions)).Select(d => d.Key).Should().BeEquivalentTo(["equipment", "voucher"]);
            (await outsider.GetAsync(new Uri($"/api/objects/salary/records/{secret.Id}", UriKind.Relative), Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await outsider.PostAsJsonAsync("/api/objects/salary/records/query", new QueryObjectRecordsRequest(), PlatformJson.Options, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await outsider.PostAsJsonAsync("/api/objects/salary/records", Record("x", new { }), PlatformJson.Options, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await outsider.PutAsJsonAsync($"/api/objects/salary/records/{secret.Id}", Record("x", new { }), PlatformJson.Options, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await outsider.DeleteAsync(new Uri($"/api/objects/salary/records/{secret.Id}", UriKind.Relative), Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await GetAsync<List<ObjectLinkTargetDto>>(outsider, "/api/objects/link-targets")).Select(t => t.Key).Should().NotContain("object.salary");
            (await outsider.GetAsync(new Uri("/api/objects/links?target=object.salary", UriKind.Relative), Ct)).IsSuccessStatusCode.Should().BeFalse();
            (await outsider.GetAsync(new Uri($"/api/objects/backlinks?target=object.salary&id={secret.Id}", UriKind.Relative), Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
            // 从成员看过去，也不提有一个限制访问的对象关联着他。
            (await GetAsync<List<ObjectBacklinkDto>>(outsider, $"/api/objects/backlinks?target=member&id={ownerId}")).Should().BeEmpty();
            (await outsider.GetStringAsync(new Uri("/api/actions", UriKind.Relative), Ct)).Should().NotContain("薪资");
            (await PostAsync<InvokeActionResponse>(outsider, "/api/actions/objects.search_records/invoke", new { @object = "薪资" })).Status.Should().NotBe("succeeded");

            // 关联到它的记录能看，关联本身只说看不到，不给名称，也不影响改别的字段。
            var seen = await GetAsync<ObjectRecordDto>(outsider, $"/api/objects/voucher/records/{voucher.Id}");
            seen.Links["salary"].Status.Should().Be(ObjectLinkStatus.Hidden);
            seen.Links["salary"].Title.Should().BeNull();
            await PutAsync<ObjectRecordDto>(outsider, $"/api/objects/voucher/records/{voucher.Id}", Record("凭证 1", new { salary = secret.Id, memo = "补充" }));
            (await ErrorsAsync(await outsider.PostAsJsonAsync("/api/objects/voucher/records", Record("凭证 2", new { salary = secret.Id }), PlatformJson.Options, Ct))).Should().ContainKey("values.salary");
        }

        // 能定义对象的人也不能借改定义绕过去。
        (await configurator.PutAsJsonAsync($"{Definitions}/{salary.Id}", Save(salary) with { Restricted = false }, PlatformJson.Options, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await configurator.DeleteAsync(new Uri($"{Definitions}/{salary.Id}", UriKind.Relative), Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorsAsync(await configurator.PostAsJsonAsync(Definitions, new SaveObjectDefinitionRequest { Key = "diary", Name = "日记", Restricted = true, Fields = [] }, PlatformJson.Options, Ct))).Should().ContainKey("restricted");
        // 列出的顺序里没有那个对象，调整顺序不受影响，也不动它的位置。
        var visible = await GetAsync<List<ObjectDefinitionDto>>(configurator, Definitions);
        var before = (await GetAsync<List<ObjectDefinitionDto>>(owner, Definitions)).ToDictionary(d => d.Key, d => d.UpdatedAt);
        (await PutAsync<List<ObjectDefinitionDto>>(configurator, $"{Definitions}/order", new ReorderObjectDefinitionsRequest { Ids = [.. visible.Select(d => d.Id).Reverse()] })).Select(d => d.Key).Should().Equal("voucher", "equipment");
        var reordered = await GetAsync<List<ObjectDefinitionDto>>(owner, Definitions);
        reordered.Select(d => d.Key).Should().Equal("voucher", "salary", "equipment");
        reordered.ToDictionary(d => d.Key, d => d.UpdatedAt).Should().Equal(before, "调整顺序不能让正在编辑定义的人保存失败");

        // 只有查看权限：能看，不能改，也不能改定义。
        (await GetAsync<ObjectRecordDto>(payroll, $"/api/objects/salary/records/{secret.Id}")).Values["amount"].GetDecimal().Should().Be(9000);
        (await GetAsync<List<ObjectDefinitionDto>>(payroll, Definitions)).Single(d => d.Key == "salary").CanManage.Should().BeFalse();
        (await payroll.PutAsJsonAsync($"/api/objects/salary/records/{secret.Id}", Record("x", new { }), PlatformJson.Options, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await payroll.DeleteAsync(new Uri($"/api/objects/salary/records/{secret.Id}", UriKind.Relative), Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 能定义对象、也能查看它，但没有它的管理权限：不能改定义，不能删除。
        var auditor = await PostAsync<RoleDto>(owner, "/api/roles", new SaveRoleRequest { Key = "auditor", Name = "审计", Features = ["objects.view", "objects.manage", "objects.configure", "objects.view.salary", "platform.members.view"] });
        using var auditing = Client(await AddMemberAsync(owner, "auditor@example.com", auditor.Id));
        (await auditing.PutAsJsonAsync($"{Definitions}/{salary.Id}", Save(salary) with { Restricted = false }, PlatformJson.Options, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await auditing.DeleteAsync(new Uri($"{Definitions}/{salary.Id}", UriKind.Relative), Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 没提到限制访问的修改不会把它放开。
        (await PutAsync<ObjectDefinitionDto>(owner, $"{Definitions}/{salary.Id}", Save(salary) with { Restricted = null, Description = "每月一条" })).Restricted.Should().BeTrue();
    }

    [Fact]
    public async Task Permissions_of_a_deleted_object_do_not_carry_over_to_a_new_one_with_the_same_key()
    {
        using var owner = Client((await RegisterAsync()).AccessToken);
        var request = new SaveObjectDefinitionRequest { Key = "salary", Name = "薪资", Restricted = true, Fields = [Field("amount", "金额", CustomFieldType.Number)] };
        var salary = await PostAsync<ObjectDefinitionDto>(owner, Definitions, request);
        var reader = await PostAsync<RoleDto>(owner, "/api/roles", new SaveRoleRequest { Key = "payroll", Name = "薪资", Features = ["objects.view", "objects.manage", "objects.view.salary", "objects.manage.salary"] });
        using var payroll = Client(await AddMemberAsync(owner, "payroll@example.com", reader.Id));
        var agent = await StarterAgentAsync(owner);
        await PutAsync<AgentDto>(owner, $"/api/agents/{agent.Id}", new SaveAgentRequest { Name = agent.Name, Title = agent.Title, Permissions = [.. agent.Permissions, "objects.view.salary"] });
        (await GetAsync<List<ObjectDefinitionDto>>(payroll, Definitions)).Should().ContainSingle();

        (await owner.DeleteAsync(new Uri($"{Definitions}/{salary.Id}", UriKind.Relative), Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await PostAsync<ObjectDefinitionDto>(owner, Definitions, request);

        (await GetAsync<List<ObjectDefinitionDto>>(payroll, Definitions)).Should().BeEmpty();
        (await GetAsync<List<RoleDto>>(owner, "/api/roles")).Single(r => r.Key == "payroll").Features.Should().BeEquivalentTo(["objects.view", "objects.manage"]);
        (await StarterAgentAsync(owner)).Permissions.Should().BeEquivalentTo(agent.Permissions);
    }

    [Fact]
    public async Task Renaming_an_option_rewrites_the_records_so_that_filters_and_later_removal_still_match()
    {
        using var client = Client((await RegisterAsync()).AccessToken);
        SaveObjectDefinitionRequest Customers(params string[] options) => new()
        {
            Key = "customer",
            Name = "会员",
            Fields = [Field("level", "等级", CustomFieldType.Select) with { Options = options }, Field("labels", "标签", CustomFieldType.MultiSelect) with { Options = options }],
        };
        var definition = await PostAsync<ObjectDefinitionDto>(client, Definitions, Customers("vip", "new"));
        var record = await PostAsync<ObjectRecordDto>(client, "/api/objects/customer/records", Record("甲", new { level = "vip", labels = new[] { "new", "vip" } }));
        await PostAsync<ObjectRecordDto>(client, "/api/objects/customer/records", Record("乙", new { level = "new" }));

        await PutAsync<ObjectDefinitionDto>(client, $"{Definitions}/{definition.Id}", Customers("VIP", "new"));
        Raw((await GetAsync<ObjectRecordDto>(client, $"/api/objects/customer/records/{record.Id}")).Values).Should().BeEquivalentTo(new Dictionary<string, string> { ["level"] = "\"VIP\"", ["labels"] = "[\"new\",\"VIP\"]" });
        (await SearchAsync(client, "customer", new QueryObjectRecordsRequest { Filters = [Filter("level", ObjectFilterOperator.Equals, "VIP")] })).Total.Should().Be(1);
        (await SearchAsync(client, "customer", new QueryObjectRecordsRequest { Filters = [Filter("labels", ObjectFilterOperator.Contains, new[] { "VIP" })] })).Total.Should().Be(1);

        await PutAsync<ObjectDefinitionDto>(client, $"{Definitions}/{definition.Id}", Customers("new"));
        Raw((await GetAsync<ObjectRecordDto>(client, $"/api/objects/customer/records/{record.Id}")).Values).Should().BeEquivalentTo(new Dictionary<string, string> { ["labels"] = "[\"new\"]" });
    }

    [Fact]
    public async Task Changing_a_definition_waits_for_records_being_saved_and_the_other_way_round()
    {
        var auth = await RegisterAsync();
        using var client = Client(auth.AccessToken);
        var equipment = await PostAsync<ObjectDefinitionDto>(client, Definitions, Equipment());
        var record = await PostAsync<ObjectRecordDto>(client, "/api/objects/equipment/records", Record("塔吊", new { code = "1", category = "起重" }));
        var narrowed = Equipment() with { Fields = [.. Equipment().Fields.Select(f => f.Key == "category" ? f with { Options = ["土方"] } : f)] };
        var key = $"object-records:{await WithDbAsync(db => db.Tenants.Select(t => t.Id).SingleAsync(Ct))}:equipment";

        // 有人正在保存（按旧定义写进“起重”，还没提交）：改定义要等他提交，再把他写的值一起清掉，他改的编码不能丢。
        Task<ObjectDefinitionDto> changing = null!;
        await WithDbAsync(async db =>
        {
            await using var saving = await db.Database.BeginTransactionAsync(Ct);
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock_shared(hashtextextended({key}, 0))", Ct);
            changing = PutAsync<ObjectDefinitionDto>(client, $"{Definitions}/{equipment.Id}", narrowed);
            (await Task.WhenAny(changing, Task.Delay(500, Ct))).Should().NotBe(changing);
            await db.Database.ExecuteSqlAsync($$"""UPDATE object_records SET field_values = '{"code": "2", "category": "起重"}' WHERE id = {{record.Id}}""", Ct);
            await saving.CommitAsync(Ct);
            return true;
        });
        await changing;
        Raw((await GetAsync<ObjectRecordDto>(client, $"/api/objects/equipment/records/{record.Id}")).Values).Should().BeEquivalentTo(new Dictionary<string, string> { ["code"] = "\"2\"" });

        // 正在改定义（还没提交）：保存要等它改完，再按新的定义检查。
        Task<HttpResponseMessage> creating = null!;
        await WithDbAsync(async db =>
        {
            await using var defining = await db.Database.BeginTransactionAsync(Ct);
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", Ct);
            creating = client.PostAsJsonAsync("/api/objects/equipment/records", Record("挖机", new { code = "3", category = "土方" }), PlatformJson.Options, Ct);
            (await Task.WhenAny(creating, Task.Delay(500, Ct))).Should().NotBe(creating);
            await db.Database.ExecuteSqlAsync($"UPDATE object_definitions SET fields = replace(fields::text, '土方', '运输')::jsonb WHERE id = {equipment.Id}", Ct);
            await defining.CommitAsync(Ct);
            return true;
        });
        (await ErrorsAsync(await creating)).Should().ContainKey("values.category");
    }

    [Fact]
    public async Task Objects_stay_inside_the_tenant_and_follow_module_and_link_permissions()
    {
        using var owner = Client((await RegisterAsync()).AccessToken);
        var equipment = await PostAsync<ObjectDefinitionDto>(owner, Definitions, Equipment() with { Fields = [.. Equipment().Fields, Field("customer", "客户", CustomFieldType.Link) with { LinkTarget = "crm_company" }] });
        var company = await PostAsync<CrmCompanyDto>(owner, "/api/crm/companies", new SaveCrmCompanyRequest { Name = "机密客户" });
        var record = await PostAsync<ObjectRecordDto>(owner, "/api/objects/equipment/records", Record("塔吊", new { code = "1", customer = company.Id }));

        using var stranger = Client((await RegisterAsync("other@example.com", "别的空间")).AccessToken);
        (await GetAsync<List<ObjectDefinitionDto>>(stranger, Definitions)).Should().BeEmpty();
        await PostAsync<ObjectDefinitionDto>(stranger, Definitions, Equipment() with { Fields = [.. Equipment().Fields, Field("customer", "客户", CustomFieldType.Link) with { LinkTarget = "crm_company" }] });
        (await stranger.GetAsync(new Uri($"/api/objects/equipment/records/{record.Id}", UriKind.Relative), Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SearchAsync(stranger, "equipment", new QueryObjectRecordsRequest())).Total.Should().Be(0);
        (await stranger.DeleteAsync(new Uri($"{Definitions}/{equipment.Id}", UriKind.Relative), Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorsAsync(await stranger.PostAsJsonAsync("/api/objects/equipment/records", Record("x", new { code = "1", customer = company.Id }), PlatformJson.Options, Ct))).Should().ContainKey("values.customer");
        (await stranger.GetAsync(new Uri($"/api/objects/backlinks?target=crm_company&id={company.Id}", UriKind.Relative), Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // 看不到客户的人看不到关联的名称，也选不到客户。
        var clerk = await PostAsync<RoleDto>(owner, "/api/roles", new SaveRoleRequest { Key = "clerk", Name = "设备员", Features = ["objects.view", "objects.manage"] });
        using var clerkClient = Client(await AddMemberAsync(owner, "clerk@example.com", clerk.Id));
        var seen = await GetAsync<ObjectRecordDto>(clerkClient, $"/api/objects/equipment/records/{record.Id}");
        seen.Links["customer"].Should().Be(new ObjectLinkDto("crm_company", company.Id, null, ObjectLinkStatus.Hidden));
        (await GetAsync<List<ObjectLinkTargetDto>>(clerkClient, "/api/objects/link-targets")).Select(t => t.Key).Should().BeEquivalentTo(["object.equipment"]);
        (await clerkClient.PostAsJsonAsync(Definitions, Equipment() with { Key = "x" }, PlatformJson.Options, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 停用客户模块（先停依赖它的进销存）后关联同样隐藏，业务对象照常使用；停用业务对象模块后接口关闭。
        (await owner.PutAsJsonAsync("/api/modules/erp", new SetModuleEnabledRequest { Enabled = false }, PlatformJson.Options, Ct)).IsSuccessStatusCode.Should().BeTrue();
        (await owner.PutAsJsonAsync("/api/modules/crm", new SetModuleEnabledRequest { Enabled = false }, PlatformJson.Options, Ct)).IsSuccessStatusCode.Should().BeTrue();
        (await GetAsync<ObjectRecordDto>(owner, $"/api/objects/equipment/records/{record.Id}")).Links["customer"].Status.Should().Be(ObjectLinkStatus.Hidden);
        await PutAsync<ObjectRecordDto>(owner, $"/api/objects/equipment/records/{record.Id}", Record("塔吊 2", new { code = "1", customer = company.Id }));
        (await owner.PutAsJsonAsync("/api/modules/objects", new SetModuleEnabledRequest { Enabled = false }, PlatformJson.Options, Ct)).IsSuccessStatusCode.Should().BeTrue();
        (await owner.GetAsync(new Uri(Definitions, UriKind.Relative), Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Actions_define_objects_and_work_with_records_by_name()
    {
        using var client = Client((await RegisterAsync()).AccessToken);
        await InvokeAsync(client, "objects.define", new
        {
            key = "equipment",
            name = "设备",
            titleLabel = "设备名称",
            fields = new object[]
            {
                new { key = "status", label = "状态", type = "select", options = new[] { "在库", "出租中" }, required = true },
                new { key = "daily_rate", label = "日租金", type = "number" },
            },
        });
        // 再次定义只补充，不删已有的字段；去掉选项要由人来做。
        var extended = await InvokeAsync(client, "objects.define", new { key = "equipment", fields = new object[] { new { key = "owner", label = "负责人", type = "link", linkTarget = "member" } } });
        extended.GetProperty("name").GetString().Should().Be("设备");
        extended.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("key").GetString()).Should().Equal("status", "daily_rate", "owner");
        var narrowed = await PostAsync<InvokeActionResponse>(client, "/api/actions/objects.define/invoke", new { key = "equipment", fields = new object[] { new { key = "status", label = "状态", type = "select", options = new[] { "在库" } } } });
        narrowed.Status.Should().NotBe("succeeded");
        narrowed.Error.Should().Contain("出租中");

        var person = (await InvokeAsync(client, "objects.find_links", new { target = "member", search = "own" })).EnumerateArray().Single().GetProperty("id").GetGuid();
        var created = await InvokeAsync(client, "objects.create_record", new { @object = "设备", title = "挖机 3 号", values = new Dictionary<string, object> { ["状态"] = "在库", ["日租金"] = 650, ["owner"] = person } });
        var recordId = created.GetProperty("id").GetGuid();
        created.GetProperty("links").GetProperty("owner").GetProperty("title").GetString().Should().Be("owner");

        var updated = await InvokeAsync(client, "objects.update_record", new { @object = "equipment", recordId, values = new Dictionary<string, object?> { ["状态"] = "出租中", ["owner"] = null } });
        updated.GetProperty("title").GetString().Should().Be("挖机 3 号");
        updated.GetProperty("values").GetRawText().Should().Be("""{"status":"出租中","daily_rate":650}""");

        var found = await InvokeAsync(client, "objects.search_records", new { @object = "设备", filters = new[] { new { field = "日租金", @operator = "at_least", value = 600 } }, sortBy = "日租金" });
        found.GetProperty("total").GetInt32().Should().Be(1);
        (await InvokeAsync(client, "objects.list_types", new { })).GetProperty("types").EnumerateArray().Single().GetProperty("recordCount").GetInt32().Should().Be(1);
        (await InvokeAsync(client, "objects.get_record", new { @object = "设备", recordId })).GetProperty("id").GetGuid().Should().Be(recordId);
        var unknown = await PostAsync<InvokeActionResponse>(client, "/api/actions/objects.get_record/invoke", new { @object = "车辆", recordId });
        unknown.Error.Should().Contain("设备（equipment）");

        // 只改名称时，没提到的类型、选项、必填和列表显示保持原样。
        var renamed = await InvokeAsync(client, "objects.define", new { key = "equipment", fields = new object[] { new { key = "status", label = "现状" } } });
        var status = renamed.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("key").GetString() == "status");
        status.GetProperty("label").GetString().Should().Be("现状");
        status.GetProperty("type").GetString().Should().Be("select");
        status.GetProperty("required").GetBoolean().Should().BeTrue();
        status.GetProperty("options").GetArrayLength().Should().Be(2);

        // 两个对象同名时不猜，要求改用标识。
        await InvokeAsync(client, "objects.define", new { key = "tool", name = "设备" });
        var ambiguous = await PostAsync<InvokeActionResponse>(client, "/api/actions/objects.get_record/invoke", new { @object = "设备", recordId });
        ambiguous.Error.Should().Contain("equipment").And.Contain("tool");
        await InvokeAsync(client, "objects.define", new { key = "tool", name = "工具" });

        await InvokeAsync(client, "objects.delete_record", new { @object = "设备", recordId });
        (await SearchAsync(client, "equipment", new QueryObjectRecordsRequest())).Total.Should().Be(0);

        // 智能体定义对象、删除记录都要先经过人。
        (await GetAsync<List<ActionDescriptorDto>>(client, "/api/actions")).Where(a => a.ModuleKey == "objects" && a.RequiresApprovalForAgents).Select(a => a.Key).Should().BeEquivalentTo(["objects.define", "objects.delete_record"]);
    }

    [Fact]
    public async Task Record_events_start_workflows_and_keep_restricted_content_out()
    {
        using var owner = Client((await RegisterAsync()).AccessToken);
        await PostAsync<ObjectDefinitionDto>(owner, Definitions, Equipment());
        await PostAsync<ObjectDefinitionDto>(owner, Definitions, new SaveObjectDefinitionRequest { Key = "salary", Name = "薪资", Restricted = true, Fields = [Field("amount", "金额", CustomFieldType.Number)] });
        var roles = await GetAsync<List<RoleDto>>(owner, "/api/roles");
        using var member = Client(await AddMemberAsync(owner, "member@example.com", roles.Single(r => r.Key == "member").Id));
        SaveWorkflowRequest Subscriber(string name, string eventType, string body) => new()
        {
            Name = name,
            Trigger = new WorkflowTriggerDto { Kind = WorkflowTriggerKind.Event, EventType = eventType },
            Steps = [new WorkflowStep { Key = "task", Name = "建任务", Kind = WorkflowStepKind.Action, ActionKey = "tasks.create", Input = JsonSerializer.SerializeToElement(new { title = body }) }],
        };
        var ownerCreated = await PostAsync<WorkflowDto>(owner, "/api/workflows", Subscriber("负责人", "objects.record_created", "新增 {{ trigger.object.name }}"));
        var memberCreated = await PostAsync<WorkflowDto>(member, "/api/workflows", Subscriber("成员", "objects.record_created", "新增 {{ trigger.object.name }}"));
        var ownerUpdated = await PostAsync<WorkflowDto>(owner, "/api/workflows", Subscriber("变化", "objects.record_updated", "变化 {{ trigger.record.id }}"));

        var secret = await PostAsync<ObjectRecordDto>(owner, "/api/objects/salary/records", Record("十二月", new { amount = 9000 }));
        var record = await PostAsync<ObjectRecordDto>(owner, "/api/objects/equipment/records", Record("塔吊", new { code = "1", daily_rate = 100 }));
        await PutAsync<ObjectRecordDto>(owner, $"/api/objects/equipment/records/{record.Id}", Record("塔吊", new { code = "1", daily_rate = 100 }));
        await PutAsync<ObjectRecordDto>(owner, $"/api/objects/equipment/records/{record.Id}", Record("塔吊", new { code = "1", daily_rate = 120, note = "调价" }));
        await PutAsync<ObjectRecordDto>(owner, $"/api/objects/salary/records/{secret.Id}", Record("十二月", new { amount = 9500 }));

        await EventuallyAsync(
            () => GetAsync<PagedResult<WorkflowRunSummaryDto>>(owner, "/api/workflows/runs"),
            r => r.Items.Count(i => i.Status == WorkflowRunStatus.Succeeded) >= 5);
        await WaitForIdleAsync();
        var runs = await WithDbAsync(db => db.WorkflowRuns.IgnoreQueryFilters().AsNoTracking().OrderBy(r => r.CreatedAt).ToListAsync(Ct));
        runs.Should().OnlyContain(r => r.Status == WorkflowRunStatus.Succeeded);
        runs.Should().OnlyContain(r => r.RestrictedTo.Count == (r.TriggerJson.Contains("salary") ? 1 : 0));
        var ownerRuns = runs.Where(r => r.WorkflowId == ownerCreated.Id).Select(r => Json(r.TriggerJson)).ToList();
        ownerRuns.Should().HaveCount(2);
        var hidden = ownerRuns.Single(p => p.GetProperty("object").GetProperty("key").GetString() == "salary");
        hidden.GetProperty("record").EnumerateObject().Select(p => p.Name).Should().Equal("id");
        hidden.GetProperty("record").GetProperty("id").GetGuid().Should().Be(secret.Id);
        var open = ownerRuns.Single(p => p.GetProperty("object").GetProperty("key").GetString() == "equipment");
        open.GetProperty("record").GetProperty("values").GetProperty("daily_rate").GetInt32().Should().Be(100);

        // 成员看不到薪资，订阅只收到设备的事件。
        runs.Where(r => r.WorkflowId == memberCreated.Id).Should().ContainSingle().Which.TriggerJson.Should().Contain("\"equipment\"");

        // 没有实际变化的保存不触发；变化事件带上改了哪些字段和原来的值，限制访问的对象不带。
        var updates = runs.Where(r => r.WorkflowId == ownerUpdated.Id).Select(r => Json(r.TriggerJson)).ToList();
        updates.Should().HaveCount(2);
        var change = updates.Single(p => p.GetProperty("object").GetProperty("key").GetString() == "equipment");
        change.GetProperty("changed").EnumerateArray().Select(c => c.GetString()).Should().BeEquivalentTo(["daily_rate", "note"]);
        change.GetProperty("previous").GetProperty("daily_rate").GetInt32().Should().Be(100);
        var quiet = updates.Single(p => p.GetProperty("object").GetProperty("key").GetString() == "salary");
        quiet.TryGetProperty("changed", out _).Should().BeFalse();
        quiet.GetRawText().Should().NotContain("9000").And.NotContain("9500").And.NotContain("十二月");
    }

    [Fact]
    public async Task New_agents_can_read_objects_but_not_change_them()
    {
        using var client = Client((await RegisterAsync()).AccessToken);
        (await StarterAgentAsync(client)).Permissions.Should().Contain(["objects.view", "objects.manage", "objects.configure"]);
        var roles = await GetAsync<List<RoleDto>>(client, "/api/roles");
        roles.Single(r => r.Key == "member").Features.Should().Contain(["objects.view", "objects.manage"]).And.NotContain("objects.configure");
        roles.Single(r => r.Key == "viewer").Features.Should().Contain("objects.view").And.NotContain("objects.manage");
    }

    private static SaveObjectDefinitionRequest Equipment() => new()
    {
        Key = "equipment",
        Name = "设备",
        TitleLabel = "设备名称",
        Fields =
        [
            Field("code", "编码", CustomFieldType.Text) with { Required = true },
            Field("category", "类别", CustomFieldType.Select) with { Options = ["起重", "土方"] },
            Field("tags", "标签", CustomFieldType.MultiSelect) with { Options = ["进口", "自有", "租入"] },
            Field("daily_rate", "日租金", CustomFieldType.Number),
            Field("bought_on", "购入日期", CustomFieldType.Date),
            Field("insured", "已投保", CustomFieldType.Checkbox),
            Field("note", "备注", CustomFieldType.LongText),
        ],
    };

    private static SaveObjectDefinitionRequest Save(ObjectDefinitionDto d) => new()
    {
        Key = d.Key,
        Name = d.Name,
        TitleLabel = d.TitleLabel,
        Restricted = d.Restricted,
        Fields = [.. d.Fields.Select(f => Field(f.Key, f.Label, f.Type) with { LinkTarget = f.LinkTarget, Options = f.Options })],
    };

    private static SaveObjectFieldItem Field(string key, string label, CustomFieldType type) => new() { Key = key, Label = label, Type = type };

    private static SaveObjectRecordRequest Record(string title, object values)
        => new() { Title = title, Values = JsonSerializer.SerializeToElement(values, PlatformJson.Options).Deserialize<Dictionary<string, JsonElement>>()! };

    private static ObjectRecordFilter Filter(string field, ObjectFilterOperator op, object? value = null)
        => new() { Field = field, Operator = op, Value = value is null ? null : JsonSerializer.SerializeToElement(value, PlatformJson.Options) };

    private static Dictionary<string, string> Raw(IReadOnlyDictionary<string, JsonElement> values)
        => values.ToDictionary(v => v.Key, v => JsonSerializer.Serialize(v.Value, PlatformJson.Options));

    private static Task<PagedResult<ObjectRecordDto>> SearchAsync(HttpClient client, string key, QueryObjectRecordsRequest request)
        => PostAsync<PagedResult<ObjectRecordDto>>(client, $"/api/objects/{key}/records/query", request);

    private static async Task<ObjectDefinitionDto> DefinitionAsync(HttpClient client, string key)
        => (await GetAsync<List<ObjectDefinitionDto>>(client, Definitions)).Single(d => d.Key == key);

    private static async Task<(int Status, string? Code)> Problem(Task<HttpResponseMessage> request)
    {
        var response = await request;
        return ((int)response.StatusCode, await CodeAsync(response));
    }

    private static async Task<Dictionary<string, string[]>> ErrorsAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors").Deserialize<Dictionary<string, string[]>>()!;
    }
}
