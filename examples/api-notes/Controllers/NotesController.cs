using Asgard.Abstractions;
using Asgard.Abstractions.AspNetCore.Controller;
using Asgard.Abstractions.AspNetCore.Model;
using Microsoft.AspNetCore.Mvc;

/// <summary>处理 HTTP 输入和 DTO → VO 映射，始终返回统一响应。</summary>
[Route("api/notes")]
public sealed class NotesController(AbsAsgardContext context, NoteService service)
    : BaseController(context)
{
    /// <summary>新增便笺；本地教学示例使用统一成功响应。</summary>
    [HttpPost]
    public async Task<ActionResult<Response<NoteVo>>> Create(
        NoteInput input, CancellationToken cancellationToken)
    {
        var dto = await service.CreateAsync(input, cancellationToken);
        return Success(new NoteVo(dto.Id, dto.Name));
    }

    /// <summary>查询便笺，不存在时返回统一 404。</summary>
    [HttpGet("{id}")]
    public async Task<ActionResult<Response<NoteVo>>> Get(string id, CancellationToken cancellationToken)
    {
        var dto = await service.GetAsync(id, cancellationToken);
        return dto is null ? NotFound<NoteVo>() : Success(new NoteVo(dto.Id, dto.Name));
    }

    /// <summary>更新标题，不允许请求重建数据库实体。</summary>
    [HttpPut("{id}")]
    public async Task<ActionResult<Response<NoteVo>>> Update(
        string id, NoteInput input, CancellationToken cancellationToken)
    {
        var dto = await service.UpdateAsync(id, input, cancellationToken);
        return dto is null ? NotFound<NoteVo>() : Success(new NoteVo(dto.Id, dto.Name));
    }

    /// <summary>物理删除便笺，结果仍使用统一响应。</summary>
    [HttpDelete("{id}")]
    public async Task<ActionResult<Response<object>>> Delete(string id, CancellationToken cancellationToken)
        => await service.DeleteAsync(id, cancellationToken) ? Success() : NotFound<object>();
}
