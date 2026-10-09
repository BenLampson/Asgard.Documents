/// <summary>编排便笺业务；仅返回 DTO，不生成 HTTP 响应。</summary>
public sealed class NoteService(NoteRepository repository)
{
    /// <summary>创建实体，主键和审计字段由服务端及实体基类管理。</summary>
    public async Task<NoteDto> CreateAsync(NoteInput input, CancellationToken cancellationToken)
    {
        var note = await repository.InsertAsync(new Note { Name = input.Name }, cancellationToken);
        return new NoteDto(note.Id, note.Name);
    }

    /// <summary>读取单个便笺；不存在时返回空值。</summary>
    public async Task<NoteDto?> GetAsync(string id, CancellationToken cancellationToken)
    {
        var note = await repository.GetAsync(id, cancellationToken);
        return note is null ? null : new NoteDto(note.Id, note.Name);
    }

    /// <summary>先从数据库查询，再修改允许字段，保留可信乐观锁版本。</summary>
    public async Task<NoteDto?> UpdateAsync(
        string id, NoteInput input, CancellationToken cancellationToken)
    {
        var note = await repository.Select.Where(n => n.Id == id).FirstAsync(cancellationToken);
        if (note is null) return null;
        note.Name = input.Name;
        note.MarkAsUpdated();
        _ = await repository.UpdateAsync(note, cancellationToken);
        return new NoteDto(note.Id, note.Name);
    }

    /// <summary>显式物理删除，不把基类 Deleted 字段当成自动软删除能力。</summary>
    public async Task<bool> DeleteAsync(string id, CancellationToken cancellationToken)
    {
        var note = await repository.Select.Where(n => n.Id == id).FirstAsync(cancellationToken);
        return note is not null && await repository.DeleteAsync(note, cancellationToken) > 0;
    }
}
