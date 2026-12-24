using AiNative.Application.Objects;
using AiNative.Contracts.Common;
using AiNative.Contracts.Objects;
using Microsoft.AspNetCore.Mvc;

namespace AiNative.Api.Controllers;

[Route("api/objects/definitions")]
public sealed class ObjectDefinitionsController : ApiControllerBase
{
    /// <summary>
    /// 自己能看到的业务对象，按显示顺序。withCounts 为 true 时附带每个对象的记录数。
    /// </summary>
    [HttpGet]
    public Task<IReadOnlyList<ObjectDefinitionDto>> List([FromQuery] bool withCounts = false) => SendAsync(new ListObjectDefinitionsQuery(withCounts));

    /// <summary>
    /// 用过的全部标识，包括看不到的和已经删除的；新建时据此挑一个没用过的。
    /// </summary>
    [HttpGet("keys")]
    public Task<IReadOnlyList<string>> Keys() => SendAsync(new ListObjectKeysQuery());

    [HttpPost]
    public Task<ObjectDefinitionDto> Create(SaveObjectDefinitionRequest request) => SendAsync(new CreateObjectDefinitionCommand(request));

    /// <summary>
    /// 整体保存定义。没有提交的字段会被删除，记录里的值也一并清除。
    /// </summary>
    [HttpPut("{id:guid}")]
    public Task<ObjectDefinitionDto> Update(Guid id, SaveObjectDefinitionRequest request) => SendAsync(new UpdateObjectDefinitionCommand(id, request));

    /// <summary>
    /// 删除业务对象和它的全部记录。
    /// </summary>
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid id)
    {
        await SendAsync(new DeleteObjectDefinitionCommand(id)).ConfigureAwait(false);
        return NoContent();
    }

    [HttpPut("order")]
    public Task<IReadOnlyList<ObjectDefinitionDto>> Reorder(ReorderObjectDefinitionsRequest request) => SendAsync(new ReorderObjectDefinitionsCommand(request));
}

[Route("api/objects/{objectKey}/records")]
public sealed class ObjectRecordsController : ApiControllerBase
{
    /// <summary>
    /// 查询记录：关键字、按字段过滤和排序、分页。
    /// </summary>
    [HttpPost("query")]
    public Task<PagedResult<ObjectRecordDto>> Query(string objectKey, QueryObjectRecordsRequest request) => SendAsync(new SearchObjectRecordsQuery(objectKey, request));

    [HttpGet("{id:guid}")]
    public Task<ObjectRecordDto> Get(string objectKey, Guid id) => SendAsync(new GetObjectRecordQuery(objectKey, id));

    [HttpPost]
    public Task<ObjectRecordDto> Create(string objectKey, SaveObjectRecordRequest request) => SendAsync(new CreateObjectRecordCommand(objectKey, request));

    /// <summary>
    /// 编辑记录，字段的值整体替换。
    /// </summary>
    [HttpPut("{id:guid}")]
    public Task<ObjectRecordDto> Update(string objectKey, Guid id, SaveObjectRecordRequest request) => SendAsync(new UpdateObjectRecordCommand(objectKey, id, request));

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(string objectKey, Guid id)
    {
        await SendAsync(new DeleteObjectRecordCommand(objectKey, id)).ConfigureAwait(false);
        return NoContent();
    }
}

[Route("api/objects")]
public sealed class ObjectLinksController : ApiControllerBase
{
    /// <summary>
    /// 关联字段可以指向哪些记录。
    /// </summary>
    [HttpGet("link-targets")]
    public Task<IReadOnlyList<ObjectLinkTargetDto>> Targets() => SendAsync(new ListObjectLinkTargetsQuery());

    /// <summary>
    /// 填写关联字段时查找对方。
    /// </summary>
    [HttpGet("links")]
    public Task<IReadOnlyList<ObjectLinkOptionDto>> Search([FromQuery] string target, [FromQuery] string? search, [FromQuery] int limit = 20)
        => SendAsync(new SearchObjectLinksQuery(target, search, limit));

    /// <summary>
    /// 哪些业务对象的记录关联到了这条记录。
    /// </summary>
    [HttpGet("backlinks")]
    public Task<IReadOnlyList<ObjectBacklinkDto>> Backlinks([FromQuery] string target, [FromQuery] Guid id) => SendAsync(new ListObjectBacklinksQuery(target, id));
}
