/// <summary>服务层结果，避免把持久化实体直接暴露给 API。</summary>
public sealed record NoteDto(string Id, string Name);
