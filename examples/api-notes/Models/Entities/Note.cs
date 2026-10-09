using Asgard.Abstractions.Data.Entities;
using FreeSql.DataAnnotations;

/// <summary>不含租户归属的本地便笺，继承主键、审计字段和乐观锁。</summary>
[Table(Name = "note")]
public sealed class Note : AbsAsgardBaseEntity
{
    /// <summary>便笺标题；只允许服务层按业务规则修改。</summary>
    [Column(Name = "name", StringLength = 128, IsNullable = false)]
    public string Name { get; set; } = string.Empty;
}
