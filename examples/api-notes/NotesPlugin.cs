using Asgard.Abstractions.Plugin;
using Asgard.Core.Plugin;

/// <summary>装配本地便笺示例；自动建表仅用于可丢弃的开发数据库。</summary>
public sealed class NotesPlugin : PluginBase
{
    /// <inheritdoc />
    public override string Id => "notes";
    /// <inheritdoc />
    public override string Name => "Notes";
    /// <inheritdoc />
    public override Version Version => new(1, 0, 0);

    /// <summary>在容器构建前显式注册本例的仓储和服务。</summary>
    protected override Task OnConfigureServicesAsync(
        IPluginServiceConfigurationContext context, CancellationToken cancellationToken)
    {
        context.Services.AddScoped<NoteRepository>();
        context.Services.AddScoped<NoteService>();
        return Task.CompletedTask;
    }

    /// <summary>在容器已构建后创建本地示例表，生产环境应替换为受控迁移。</summary>
    protected override Task OnInitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        GetService<IFreeSql>().CodeFirst.SyncStructure<Note>();
        return Task.CompletedTask;
    }
}
