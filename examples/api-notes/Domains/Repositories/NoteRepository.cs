using Asgard.Abstractions.Caching;
using Asgard.Abstractions.Data;

/// <summary>通过框架仓储访问便笺，保留缓存及仓储上下文的完整接线。</summary>
public sealed class NoteRepository(
    IFreeSql fsql, IAsgardCache cache, ILogger<NoteRepository> logger,
    IAsgardRepositoryContext repositoryContext)
    : AbsAsgardRepositoryBase<Note, string>(fsql, cache, logger, repositoryContext);
