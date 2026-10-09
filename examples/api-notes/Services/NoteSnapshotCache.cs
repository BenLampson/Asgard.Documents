using Asgard.Abstractions.Caching;

/// <summary>演示自定义 DTO 缓存；它与仓储内置实体缓存是独立的失效边界。</summary>
public sealed class NoteSnapshotCache(NoteService notes, IAsgardCache cache)
{
    /// <summary>缓存未命中或禁用时从业务数据源读取；不缓存不存在结果。</summary>
    public async Task<NoteDto?> GetAsync(string id, CancellationToken cancellationToken)
    {
        var key = Key(id);
        var cached = await cache.GetAsync<NoteDto>(key, cancellationToken);
        if (cached is not null) return cached;
        var note = await notes.GetAsync(id, cancellationToken);
        if (note is not null)
            await cache.SetAsync(key, note, TimeSpan.FromMinutes(2), cancellationToken);
        return note;
    }

    /// <summary>业务写入成功后失效自定义键；数据库已成功时不应盲目重放写入。</summary>
    public async Task<NoteDto?> UpdateAsync(string id, NoteInput input, CancellationToken cancellationToken)
    {
        var note = await notes.UpdateAsync(id, input, cancellationToken);
        await cache.RemoveAsync(Key(id), CancellationToken.None);
        return note;
    }

    /// <summary>物理删除后失效自定义键，即使记录原本不存在也清理旧快照。</summary>
    public async Task<bool> DeleteAsync(string id, CancellationToken cancellationToken)
    {
        var deleted = await notes.DeleteAsync(id, cancellationToken);
        await cache.RemoveAsync(Key(id), CancellationToken.None);
        return deleted;
    }

    /// <summary>使用版本化前缀；本地便笺为普通实体，不包含租户或权限敏感数据。</summary>
    private static string Key(string id) => $"notes:detail:v1:{id}";
}
