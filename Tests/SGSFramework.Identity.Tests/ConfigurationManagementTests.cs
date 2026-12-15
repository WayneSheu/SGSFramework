using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.Core.Abstractions.Entities.SystemConfigurations;
using SGSFramework.Core.Abstractions.Entities.SystemSettings;
using SGSFramework.Core.Abstractions.Identities;
using SGSFramework.Core.Configurations.Management;
using SGSFramework.Identity.Services.ConfigurationManagement;
using System.Text.Json;
using Xunit;

namespace SGSFramework.Identity.Tests;

/// <summary>配置管理組件（SystemConfigurations）行為測試</summary>
public sealed class ConfigurationManagementTests
{
    private const string Module = "SGS.Modules.DEMO";

    private sealed class TestDbContext(DbContextOptions<TestDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.ApplyConfiguration(new SystemConfigurationEntityConfiguration());
            modelBuilder.ApplyConfiguration(new SystemSettingChangeLogConfiguration());
        }
    }

    /// <summary>測試用保護器：加上可辨識前綴，避免依賴靜態的 FieldEncryptor</summary>
    private sealed class FakeProtector : IConfigurationProtector
    {
        public string Protect(string plainText) => plainText.StartsWith("enc:", StringComparison.Ordinal) ? plainText : "enc:" + plainText;
        public string Unprotect(string storedValue) => storedValue.StartsWith("enc:", StringComparison.Ordinal) ? storedValue[4..] : storedValue;
    }

    private readonly DbContextOptions<TestDbContext> _options = new DbContextOptionsBuilder<TestDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;

    private readonly FakeProtector _protector = new();
    private readonly ConfigurationCache _cache;
    private readonly ServiceProvider _provider;
    private int _dbCreations;

    private readonly IConfigurationCacheInvalidator _invalidator = Substitute.For<IConfigurationCacheInvalidator>();
    private readonly IPermissionChangeNotifier _notifier = Substitute.For<IPermissionChangeNotifier>();
    private readonly ICurrentUserService _user = Substitute.For<ICurrentUserService>();
    private readonly TestDbContext _db;

    public ConfigurationManagementTests()
    {
        _cache = new ConfigurationCache(new MemoryCache(new MemoryCacheOptions()), Microsoft.Extensions.Options.Options.Create(new ConfigurationManagementOptions()));
        _db = new TestDbContext(_options);
        _user.UserName.Returns("tester");
        _user.UserId.Returns(Guid.NewGuid().ToString());

        var services = new ServiceCollection();
        services.AddScoped<DbContext>(_ =>
        {
            Interlocked.Increment(ref _dbCreations);
            return new TestDbContext(_options);
        });
        _provider = services.BuildServiceProvider();
    }

    private PluginConfigurationSeeder CreateSeeder() =>
        new(_db, _protector, TimeProvider.System, NullLogger<PluginConfigurationSeeder>.Instance);

    private IPluginConfigAccessor CreateAccessor(string module = Module) =>
        new PluginConfigAccessorFactory(_provider.GetRequiredService<IServiceScopeFactory>(), _cache, _protector).For(module);

    private SystemConfigurationUpdateService CreateUpdater() =>
        new(_db, _protector, _invalidator, _user, _notifier, TimeProvider.System, NullLogger<SystemConfigurationUpdateService>.Instance);

    private static readonly PluginConfigDefinition[] Defaults =
    [
        new("MaxRetry", "連線", "最大重試次數", "3"),
        new("ApiKey", "連線", "上游金鑰", "seed-secret", IsMasked: true, IsRequired: true),
        new("Mode", "連線", "模式", "Fast", IsReadOnly: true),
        new("DeployOnly", "部署", "部署階段", "x", EffectiveStage: ConfigEffectiveStage.Deploy)
    ];

    private async Task<SystemConfiguration> RowAsync(string param, string module = Module) =>
        await _db.Set<SystemConfiguration>().AsNoTracking().SingleAsync(x => x.ModuleCode == module && x.ParamName == param);

    // ---------- Seeder ----------

    [Fact]
    public async Task Seeder_新增預設值且遮蔽型初始值加密()
    {
        await CreateSeeder().SeedAsync(Module, Defaults);

        var plain = await RowAsync("MaxRetry");
        plain.ParamValue.Should().Be("3");
        plain.Version.Should().Be(1);

        var masked = await RowAsync("ApiKey");
        masked.ParamValue.Should().Be("enc:seed-secret");
        masked.DefaultValue.Should().BeNull("遮蔽型預設值不以明文落地");
    }

    [Fact]
    public async Task Seeder_重複執行冪等且保留既有值與版本()
    {
        await CreateSeeder().SeedAsync(Module, Defaults);
        var row = await _db.Set<SystemConfiguration>().SingleAsync(x => x.ParamName == "MaxRetry");
        row.ParamValue = "9";
        row.Version = 5;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var changed = Defaults.Select(d => d.ParamName == "MaxRetry" ? d with { Description = "新的說明" } : d).ToArray();
        await CreateSeeder().SeedAsync(Module, changed);
        await CreateSeeder().SeedAsync(Module, changed);

        (await _db.Set<SystemConfiguration>().CountAsync()).Should().Be(4);
        var after = await RowAsync("MaxRetry");
        after.ParamValue.Should().Be("9");
        after.Version.Should().Be(5, "僅描述改變，不影響快取內容");
        after.Description.Should().Be("新的說明");
    }

    [Fact]
    public async Task Seeder_遮蔽旗標改變時轉換儲存形式並遞增版本()
    {
        await CreateSeeder().SeedAsync(Module, [new("Token", "c", "d", "abc")]);
        await CreateSeeder().SeedAsync(Module, [new("Token", "c", "d", "abc", IsMasked: true)]);

        var row = await RowAsync("Token");
        row.IsMasked.Should().BeTrue();
        row.ParamValue.Should().Be("enc:abc");
        row.Version.Should().Be(2);
    }

    // ---------- Accessor ----------

    [Fact]
    public async Task Accessor_型別轉換與自動解密()
    {
        await CreateSeeder().SeedAsync(Module, Defaults);
        var accessor = CreateAccessor();

        (await accessor.GetValueAsync<int>("MaxRetry")).Should().Be(3);
        (await accessor.GetValueAsync<string>("ApiKey")).Should().Be("seed-secret");
        (await accessor.GetValueAsync<string>("Mode")).Should().Be("Fast");
        (await accessor.GetValueAsync<int>("Missing", 42)).Should().Be(42);
    }

    [Fact]
    public async Task Accessor_無法跨模組讀取()
    {
        await CreateSeeder().SeedAsync(Module, Defaults);
        _db.Set<SystemConfiguration>().Add(new SystemConfiguration
        {
            ScopeType = ConfigScopeType.System, ModuleCode = "", ParamName = "SysOnly", Category = "c", Description = "d", ParamValue = "sys"
        });
        await _db.SaveChangesAsync();

        var other = CreateAccessor("SGS.Modules.OTHER");
        (await other.GetValueAsync<string>("MaxRetry", "fallback")).Should().Be("fallback");
        (await other.GetValueAsync<string>("SysOnly", "fallback")).Should().Be("fallback", "主系統參數不可由外掛讀取");
        (await CreateAccessor().GetValueAsync<string>("SysOnly", "fallback")).Should().Be("fallback");
    }

    [Fact]
    public async Task Accessor_快取命中不再查庫_失效後重新載入()
    {
        await CreateSeeder().SeedAsync(Module, Defaults);
        var accessor = CreateAccessor();
        (await accessor.GetValueAsync<int>("MaxRetry")).Should().Be(3);
        var creationsAfterFirst = _dbCreations;

        // 直接改資料庫（模擬他節點寫入），未失效前仍讀到快取值
        var row = await _db.Set<SystemConfiguration>().SingleAsync(x => x.ParamName == "MaxRetry");
        row.ParamValue = "7";
        row.Version++;
        await _db.SaveChangesAsync();

        (await accessor.GetValueAsync<int>("MaxRetry")).Should().Be(3);
        _dbCreations.Should().Be(creationsAfterFirst, "快取命中零查庫");

        _cache.Remove(ConfigurationCache.Key(ConfigScopeType.Plugin, Module, "MaxRetry"));
        (await accessor.GetValueAsync<int>("MaxRetry")).Should().Be(7);
    }

    [Fact]
    public async Task Accessor_併發讀取只查庫一次()
    {
        await CreateSeeder().SeedAsync(Module, Defaults);
        var accessor = CreateAccessor();
        var before = _dbCreations;

        var results = await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => accessor.GetValueAsync<int>("MaxRetry")));

        results.Should().OnlyContain(v => v == 3);
        (_dbCreations - before).Should().Be(1);
    }

    [Fact]
    public async Task Accessor_型別轉換失敗的訊息不含設定值()
    {
        await CreateSeeder().SeedAsync(Module, [new("Secret", "c", "d", "not-a-number", IsMasked: true)]);

        var act = () => CreateAccessor().GetValueAsync<int>("Secret");

        var ex = (await act.Should().ThrowAsync<InvalidOperationException>()).Which;
        ex.Message.Should().NotContain("not-a-number");
    }

    // ---------- Update ----------

    private async Task<Guid> IdAsync(string param) => (await RowAsync(param)).Id;

    [Fact]
    public async Task Update_唯讀與部署階段不可修改()
    {
        await CreateSeeder().SeedAsync(Module, Defaults);
        var updater = CreateUpdater();

        await updater.Invoking(u => u.UpdateAsync(IdAsync("Mode").Result, new ConfigUpdateRequest { Value = "Slow", ExpectedVersion = 1 }, null))
            .Should().ThrowAsync<ConfigurationReadOnlyException>();
        await updater.Invoking(u => u.UpdateAsync(IdAsync("DeployOnly").Result, new ConfigUpdateRequest { Value = "y", ExpectedVersion = 1 }, null))
            .Should().ThrowAsync<ConfigurationReadOnlyException>();
    }

    [Fact]
    public async Task Update_版本不符回報衝突且不寫入()
    {
        await CreateSeeder().SeedAsync(Module, Defaults);
        var id = await IdAsync("MaxRetry");

        var act = () => CreateUpdater().UpdateAsync(id, new ConfigUpdateRequest { Value = "5", ExpectedVersion = 99 }, null);

        var ex = (await act.Should().ThrowAsync<ConfigurationConflictException>()).Which;
        ex.CurrentVersion.Should().Be(1);
        (await RowAsync("MaxRetry")).ParamValue.Should().Be("3");
    }

    [Fact]
    public async Task Update_必填不可為空()
    {
        await CreateSeeder().SeedAsync(Module, Defaults);
        var id = await IdAsync("ApiKey");

        await CreateUpdater().Invoking(u => u.UpdateAsync(id, new ConfigUpdateRequest { Value = "  ", ExpectedVersion = 1 }, null))
            .Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task Update_遮蔽值未變保留原密文與版本()
    {
        await CreateSeeder().SeedAsync(Module, Defaults);
        var id = await IdAsync("ApiKey");

        var dto = await CreateUpdater().UpdateAsync(id, new ConfigUpdateRequest { Value = ConfigItemDto.MaskSymbol, ExpectedVersion = 1 }, null);

        dto.Version.Should().Be(1);
        (await RowAsync("ApiKey")).ParamValue.Should().Be("enc:seed-secret");
        await _invalidator.DidNotReceiveWithAnyArgs().InvalidateAsync(default, default!, default!, default);
    }

    [Fact]
    public async Task Update_遮蔽值變更加密遞增版本並於提交後失效快取()
    {
        await CreateSeeder().SeedAsync(Module, Defaults);
        var id = await IdAsync("ApiKey");

        var dto = await CreateUpdater().UpdateAsync(id, new ConfigUpdateRequest { Value = "new-secret", ExpectedVersion = 1 }, "10.0.0.1");

        dto.Version.Should().Be(2);
        dto.Value.Should().BeNull();
        dto.MaskedValue.Should().Be(ConfigItemDto.MaskSymbol);
        (await RowAsync("ApiKey")).ParamValue.Should().Be("enc:new-secret");
        await _invalidator.Received(1).InvalidateAsync(ConfigScopeType.Plugin, Module, "ApiKey", Arg.Any<CancellationToken>());
        await _notifier.Received(1).BroadcastAsync(ConfigurationManagementKeys.ChangedReason, ConfigurationManagementKeys.Category, Arg.Any<CancellationToken>());

        var log = await _db.Set<SystemSettingChangeLog>().SingleAsync();
        log.Summary.Should().NotContain("new-secret").And.NotContain("seed-secret");
        log.ClientIp.Should().Be("10.0.0.1");
    }

    [Fact]
    public async Task Update_快取失效或推播失敗不回滾已寫入的設定()
    {
        await CreateSeeder().SeedAsync(Module, Defaults);
        var id = await IdAsync("MaxRetry");
        _invalidator.InvalidateAsync(default, default!, default!, default).ReturnsForAnyArgs<Task>(_ => throw new InvalidOperationException("redis down"));
        _notifier.BroadcastAsync(default!, default(string), default).ReturnsForAnyArgs<Task>(_ => throw new InvalidOperationException("hub down"));

        var dto = await CreateUpdater().UpdateAsync(id, new ConfigUpdateRequest { Value = "8", ExpectedVersion = 1 }, null);

        dto.Value.Should().Be("8");
        (await RowAsync("MaxRetry")).Version.Should().Be(2);
    }

    // ---------- Query ----------

    [Fact]
    public async Task Query_遮蔽型不回傳明文或密文()
    {
        await CreateSeeder().SeedAsync(Module, Defaults);
        var query = new SystemConfigurationQueryService(_db);

        var page = await query.SearchAsync(new ConfigSearchRequest { ModuleCode = Module, PageSize = 500 });

        page.PageSize.Should().Be(ConfigSearchRequest.MaxPageSize);
        page.TotalCount.Should().Be(4);
        var masked = page.Items.Single(x => x.ParamName == "ApiKey");
        masked.Value.Should().BeNull();
        masked.HasValue.Should().BeTrue();
        masked.MaskedValue.Should().Be(ConfigItemDto.MaskSymbol);
        var json = JsonSerializer.Serialize(page);
        json.Should().NotContain("seed-secret").And.NotContain("enc:");

        page.Items.Single(x => x.ParamName == "Mode").IsEditable.Should().BeFalse();
        page.Items.Single(x => x.ParamName == "MaxRetry").IsEditable.Should().BeTrue();
    }

    [Fact]
    public async Task Query_依關鍵字與分類篩選並分頁()
    {
        await CreateSeeder().SeedAsync(Module, Defaults);
        var query = new SystemConfigurationQueryService(_db);

        (await query.SearchAsync(new ConfigSearchRequest { Keyword = "重試" })).Items.Should().ContainSingle(x => x.ParamName == "MaxRetry");
        (await query.SearchAsync(new ConfigSearchRequest { Category = "連線", PageSize = 2, PageIndex = 2 })).Items.Should().HaveCount(1);
        (await query.GetModuleCodesAsync()).Should().Equal(Module);
    }

    // ---------- Version polling ----------

    [Fact]
    public async Task 版本輪詢偵測他節點異動並失效本機快取()
    {
        await CreateSeeder().SeedAsync(Module, Defaults);
        var accessor = CreateAccessor();
        (await accessor.GetValueAsync<int>("MaxRetry")).Should().Be(3);

        var sync = new DbVersionPollingCacheSync(_provider.GetRequiredService<IServiceScopeFactory>(), _cache,
            Microsoft.Extensions.Options.Options.Create(new ConfigurationManagementOptions()), NullLogger<DbVersionPollingCacheSync>.Instance);
        (await sync.PollOnceAsync(CancellationToken.None)).Should().Be(0, "版本相同不失效");

        var row = await _db.Set<SystemConfiguration>().SingleAsync(x => x.ParamName == "MaxRetry");
        row.ParamValue = "11";
        row.Version++;
        await _db.SaveChangesAsync();

        (await sync.PollOnceAsync(CancellationToken.None)).Should().Be(1);
        (await accessor.GetValueAsync<int>("MaxRetry")).Should().Be(11);
    }
}
