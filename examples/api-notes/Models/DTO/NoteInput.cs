using System.ComponentModel.DataAnnotations;

/// <summary>仅接受可编辑字段，不接受主键、版本、审计或租户字段。</summary>
public sealed record NoteInput(
    [Required, StringLength(128, MinimumLength = 1)] string Name);
