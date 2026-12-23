using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.Core.Abstractions.Entities.SystemSettings;
using SGSFramework.Core.Abstractions.Governance;
using SGSFramework.Core.Abstractions.Identities;
using SGSFramework.Core.SystemSettings;
using SGSFramework.Identity.Abstractions;
using SGSFramework.Identity.DTOs;
using SGSFramework.Identity.Services;
using Xunit;

namespace SGSFramework.Identity.Tests;

/// <summary>
/// 系統配置「版本端點資料來源」與「廣播帶類別」行為測試
/// </summary>
public sealed class SystemSettingsVersionTests
{
    private sealed class TestDbContext(DbContextOptions<TestDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.ApplyConfiguration(new SystemSettingChangeLogConfiguration());
            modelBuilder.ApplyConfiguration(new SystemSettingFieldDescriptionConfiguration());
            modelBuilder.Entity<SystemSetting>().ToTable("SystemSettings").HasKey(x => x.Key);
        }
    }

    private readonly TestDbContext _db = new(new DbContextOptionsBuilder<TestDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .Options);

    private readonly SGSFramework.Core.Health.HealthOptions _healthOptions = new();
    private readonly HealthSettingsRuntime _healthRuntime;
    private readonly IPermissionChangeNotifier _notifier = Substitute.For<IPermissionChangeNotifier>();
    private readonly IRoleGovernanceService _roleGovernance = Substitute.For<IRoleGovernanceService>();
    private readonly IModuleStatusReader _moduleStatus = Substitute.For<IModuleStatusReader>();
    private readonly IWorkflowGovernanceSettings _workflow = Substitute.For<IWorkflowGovernanceSettings>();

    /// <summary>預設所有外掛模組皆可用（個別測試再縮減）</summary>
    private static readonly string[] AllModules =
        [BuiltInSettingCategories.PmsModule, BuiltInSettingCategories.DfmModule, BuiltInSettingCategories.RulModule, BuiltInSettingCategories.QtnModule, BuiltInSettingCategories.ReqModule];

    private void SetActiveModules(params string[] modules) =>
        _moduleStatus.GetActiveModuleNamesAsync(Arg.Any<CancellationToken>())
            .Returns(new HashSet<string>(modules, StringComparer.OrdinalIgnoreCase));

    public SystemSettingsVersionTests()
    {
        _healthRuntime = new HealthSettingsRuntime(Microsoft.Extensions.Options.Options.Create(_healthOptions));
        SetActiveModules(AllModules);
    }

    /// <summary>測試用的外掛 Option 類別（含敏感欄位與巢狀物件）</summary>
    public sealed class DemoOptions
    {
        public string Name { get; set; } = "demo";
        public int Limit { get; set; } = 5;
        public string ApiKey { get; set; } = "super-secret-key";
        public NestedOptions Nested { get; set; } = new();
    }

    public sealed class NestedOptions
    {
        public string ClientSecret { get; set; } = "nested-secret";
        public string Url { get; set; } = "https://example.test";
    }

    private const string DemoModule = "SGS.Modules.DEMO";

    private static OptionsSettingCategory<DemoOptions> CreateDemoCategory() => new(
        new TestOptionsMonitor<DemoOptions>(new DemoOptions()), "demo", "示範模組", DemoModule, "Demo");

    private sealed class TestOptionsMonitor<T>(T value) : Microsoft.Extensions.Options.IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private SystemSettingCategoryCatalog CreateCatalog() =>
        new([.. BuiltInSettingCategories.Create(), CreateDemoCategory()], _moduleStatus);

    private SystemSettingsService CreateSut()
    {
        var currentUser = Substitute.For<ICurrentUserService>();
        currentUser.UserName.Returns("tester");

        return new SystemSettingsService(
            _db,
            new MemoryCache(new MemoryCacheOptions()),
            currentUser,
            _notifier,
            _moduleStatus,
            CreateCatalog(),
            new IdentityPolicyRuntime(Microsoft.Extensions.Options.Options.Create(new IdentityOptions())),
            _roleGovernance,
            _healthRuntime,
            _workflow,
            TimeProvider.System,
            NullLogger<SystemSettingsService>.Instance);
    }

    private void AddLog(string settingKey, DateTimeOffset createdAt) =>
        _db.Set<SystemSettingChangeLog>().Add(new SystemSettingChangeLog
        {
            SettingKey = settingKey,
            Summary = "測試異動",
            CreatedAt = createdAt
        });

    [Fact]
    public async Task GetVersions_NoLogs_AllRegisteredCategoriesReturnZero()
    {
        var result = await CreateSut().GetVersionsAsync();

        result.Versions.Keys.Should().BeEquivalentTo(SystemSettingCategories.KeyByCategory.Keys);
        result.Versions.Values.Should().OnlyContain(v => v.Version == 0 && v.UpdatedAt == null);
    }

    [Fact]
    public async Task GetVersions_ReturnsLatestLogTimestampPerCategory()
    {
        var older = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
        var newer = new DateTimeOffset(2026, 12, 10, 9, 30, 0, TimeSpan.Zero);
        var branding = SystemSettingCategories.KeyByCategory[SystemSettingCategories.Branding];
        var workflow = SystemSettingCategories.KeyByCategory[SystemSettingCategories.WorkflowGovernance];

        AddLog(branding, older);
        AddLog(branding, newer);
        AddLog(workflow, older);
        AddLog("UnregisteredKey", newer.AddDays(5)); // 未登記的類別不應出現在版本中
        await _db.SaveChangesAsync();

        var result = await CreateSut().GetVersionsAsync();

        result.Versions[SystemSettingCategories.Branding].Version.Should().Be(newer.ToUnixTimeMilliseconds());
        result.Versions[SystemSettingCategories.WorkflowGovernance].Version.Should().Be(older.ToUnixTimeMilliseconds());
        result.Versions[SystemSettingCategories.IdentityPolicy].Version.Should().Be(0);
        result.Versions[SystemSettingCategories.RoleGovernance].Version.Should().Be(0);
        result.Versions.Should().HaveCount(SystemSettingCategories.KeyByCategory.Count);
    }

    [Fact]
    public async Task UpdateRoleGovernance_Changed_BroadcastsWithRoleGovernanceCategory()
    {
        _roleGovernance.IsApprovalRequiredAsync(Arg.Any<CancellationToken>()).Returns(false);
        _roleGovernance.DefaultRequireApproval.Returns(false);

        await CreateSut().UpdateRoleGovernanceAsync(new RoleGovernanceSettingsDto { RequireApproval = true }, "127.0.0.1");

        await _notifier.Received(1).BroadcastAsync(
            SystemSettingKeys.ChangedReason, SystemSettingCategories.RoleGovernance, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UpdateRoleGovernance_Unchanged_DoesNotBroadcast()
    {
        _roleGovernance.IsApprovalRequiredAsync(Arg.Any<CancellationToken>()).Returns(true);
        _roleGovernance.DefaultRequireApproval.Returns(true);

        await CreateSut().UpdateRoleGovernanceAsync(new RoleGovernanceSettingsDto { RequireApproval = true }, "127.0.0.1");

        await _notifier.DidNotReceiveWithAnyArgs().BroadcastAsync(default!, default(string), default);
    }

    [Fact]
    public async Task UpdateBranding_Changed_BroadcastsWithBrandingCategoryAndWritesLogThatBumpsVersion()
    {
        var sut = CreateSut();
        var before = await sut.GetVersionsAsync();

        await sut.UpdateBrandingAsync(new BrandingSettingsDto { SystemTitle = "新的系統標題" }, "127.0.0.1");

        await _notifier.Received(1).BroadcastAsync(
            SystemSettingKeys.ChangedReason, SystemSettingCategories.Branding, Arg.Any<CancellationToken>());

        var after = await sut.GetVersionsAsync();
        before.Versions[SystemSettingCategories.Branding].Version.Should().Be(0);
        after.Versions[SystemSettingCategories.Branding].Version.Should().BeGreaterThan(0);
        after.Versions[SystemSettingCategories.IdentityPolicy].Version.Should().Be(0);
    }

    // ===== 外掛模組專屬欄位的可用性 =====

    private static readonly string[] AllWorkflowFields =
    [
        "contractSeparationRequired", "crDualSignoffRequired", "pmsContractUseWorkflow", "pmsCrUseWorkflow",
        "dfmApprovalRequired", "dfmUseWorkflow", "rulUseWorkflow", "qtnUseWorkflow", "reqUseWorkflow"
    ];

    /// <summary>預設值：核心設定皆為「啟用審批」，RUL 已走工作流程（用來驗證不可用欄位的既有值被保留）</summary>
    private void SetupWorkflowGovernanceDefaults(bool rulUseWorkflow)
    {
        _workflow.IsContractSeparationRequiredAsync(Arg.Any<CancellationToken>()).Returns(true);
        _workflow.IsCrDualSignoffRequiredAsync(Arg.Any<CancellationToken>()).Returns(true);
        _workflow.IsDfmApprovalRequiredAsync(Arg.Any<CancellationToken>()).Returns(true);
        _workflow.IsDfmWorkflowEnabledAsync(Arg.Any<CancellationToken>()).Returns(false);
        _workflow.IsWorkflowEnabledAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(false);
        _workflow.IsWorkflowEnabledAsync(WorkflowModuleKeys.Rul, Arg.Any<CancellationToken>()).Returns(rulUseWorkflow);
        _workflow.DefaultContractSeparationRequired.Returns(true);
        _workflow.DefaultCrDualSignoffRequired.Returns(true);
        _workflow.DefaultDfmApprovalRequired.Returns(true);
        _workflow.DefaultDfmWorkflowEnabled.Returns(false);
    }

    [Fact]
    public async Task GetVersions_AllWorkflowModulesUnavailable_OmitsWorkflowCategory()
    {
        SetActiveModules(); // 沒有任何外掛模組可用

        var result = await CreateSut().GetVersionsAsync();

        result.Versions.Keys.Should().NotContain(SystemSettingCategories.WorkflowGovernance);
        result.Versions.Keys.Should().Contain([
            SystemSettingCategories.Branding, SystemSettingCategories.IdentityPolicy, SystemSettingCategories.RoleGovernance]);
    }

    [Fact]
    public async Task GetVersions_OneModuleUnavailable_ListsOnlyItsFields()
    {
        SetActiveModules(BuiltInSettingCategories.PmsModule, BuiltInSettingCategories.DfmModule, BuiltInSettingCategories.QtnModule, BuiltInSettingCategories.ReqModule); // RUL 卸載

        var result = await CreateSut().GetVersionsAsync();

        result.Versions[SystemSettingCategories.WorkflowGovernance].UnavailableFields.Should().BeEquivalentTo(["rulUseWorkflow"]);
        result.Versions[SystemSettingCategories.Branding].UnavailableFields.Should().BeEmpty();
    }

    [Fact]
    public async Task GetSettings_AllWorkflowModulesUnavailable_ThrowsArgumentException()
    {
        SetActiveModules();

        var act = () => CreateSut().GetSettingsAsync(SystemSettingCategories.WorkflowGovernance);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task GetSettings_OneModuleUnavailable_ReportsUnavailableFields()
    {
        SetupWorkflowGovernanceDefaults(rulUseWorkflow: true);
        SetActiveModules(BuiltInSettingCategories.PmsModule, BuiltInSettingCategories.DfmModule, BuiltInSettingCategories.QtnModule, BuiltInSettingCategories.ReqModule);

        var result = await CreateSut().GetSettingsAsync(SystemSettingCategories.WorkflowGovernance);

        result.WorkflowGovernance.UnavailableFields.Should().BeEquivalentTo(["rulUseWorkflow"]);
    }

    [Fact]
    public async Task GetSettings_NoOwnerModuleActive_ReportsAllFieldsUnavailable()
    {
        SetupWorkflowGovernanceDefaults(rulUseWorkflow: false);
        SetActiveModules(); // 所有外掛模組皆未啟用

        var result = await CreateSut().GetSettingsAsync();

        result.WorkflowGovernance.UnavailableFields.Should().NotBeEmpty("類別整體不可用時，前端須據此隱藏所有卡片");
    }

    [Fact]
    public async Task GetSettings_AllModulesAvailable_NoUnavailableFields()
    {
        SetupWorkflowGovernanceDefaults(rulUseWorkflow: false);

        var result = await CreateSut().GetSettingsAsync(SystemSettingCategories.WorkflowGovernance);

        result.WorkflowGovernance.UnavailableFields.Should().BeEmpty();
    }

    [Fact]
    public async Task UpdateWorkflowGovernance_UnavailableFieldIsIgnoredAndStoredValueKept()
    {
        SetupWorkflowGovernanceDefaults(rulUseWorkflow: true);
        SetActiveModules(BuiltInSettingCategories.PmsModule, BuiltInSettingCategories.DfmModule, BuiltInSettingCategories.QtnModule, BuiltInSettingCategories.ReqModule); // RUL 卸載

        // 傳入把 RUL 改為 false（應被忽略）並同時停用 CR 雙簽（應生效）
        var result = await CreateSut().UpdateWorkflowGovernanceAsync(
            new WorkflowGovernanceSettingsDto { CrDualSignoffRequired = false, RulUseWorkflow = false }, "127.0.0.1");

        result.RulUseWorkflow.Should().BeTrue("RUL 不可用，既有值必須保留");
        result.CrDualSignoffRequired.Should().BeFalse();
        result.UnavailableFields.Should().BeEquivalentTo(["rulUseWorkflow"]);

        var row = await _db.Set<SystemSetting>().SingleAsync(s => s.Key == SystemSettingKeys.WorkflowGovernance);
        row.Value.Should().Contain("RUL", "儲存內容仍包含不可用模組既有的設定，模組裝回後可延續");

        var log = await _db.Set<SystemSettingChangeLog>().SingleAsync();
        log.Summary.Should().Contain("CR").And.NotContain("規則變更核准", "不可用欄位的異動不應出現在紀錄");
    }

    [Fact]
    public async Task UpdateWorkflowGovernance_AllModulesUnavailable_ThrowsArgumentException()
    {
        SetupWorkflowGovernanceDefaults(rulUseWorkflow: false);
        SetActiveModules();

        var act = () => CreateSut().UpdateWorkflowGovernanceAsync(new WorkflowGovernanceSettingsDto(), "127.0.0.1");

        await act.Should().ThrowAsync<ArgumentException>();
        await _notifier.DidNotReceiveWithAnyArgs().BroadcastAsync(default!, default(string), default);
    }

    [Fact]
    public void FieldOwnership_CoversEveryWorkflowGovernanceSettingField()
    {
        var owned = BuiltInSettingCategories.Create()
            .Single(c => c.Code == SystemSettingCategories.WorkflowGovernance).Fields.Select(f => f.Name);

        owned.Should().BeEquivalentTo(AllWorkflowFields);
    }

    // ===== 類別目錄（外掛 Option 自註冊）=====

    [Fact]
    public async Task Catalog_ModuleCategory_VisibleOnlyWhenOwnerModuleActive()
    {
        SetActiveModules(DemoModule);
        (await CreateCatalog().GetAvailabilityAsync("demo")).Available.Should().BeTrue();

        SetActiveModules(); // 卸載 / 停用 / 未安裝
        var availability = await CreateCatalog().GetAvailabilityAsync("demo");
        availability.Registered.Should().BeTrue();
        availability.Available.Should().BeFalse();
    }

    [Fact]
    public async Task Catalog_DuplicateCode_FailsFast()
    {
        var act = () => new SystemSettingCategoryCatalog([CreateDemoCategory(), CreateDemoCategory()], _moduleStatus);

        act.Should().Throw<InvalidOperationException>().WithMessage("*demo*");
        await Task.CompletedTask;
    }

    [Fact]
    public async Task GetSettings_UnknownCategory_ThrowsAndListsValidCodes()
    {
        var act = () => CreateSut().GetSettingsAsync("no-such-category");

        (await act.Should().ThrowAsync<ArgumentException>()).WithMessage("*branding*demo*");
    }

    [Fact]
    public async Task OptionsCategory_EffectiveValues_MaskSensitiveFields()
    {
        var demo = (await CreateDemoCategory().GetEffectiveAsync())!;

        demo["name"]!.GetValue<string>().Should().Be("demo");
        demo["limit"]!.GetValue<int>().Should().Be(5);
        demo["apiKey"]!.GetValue<string>().Should().Be(OptionsSettingCategory<DemoOptions>.MaskedValue);
        demo["nested"]!["clientSecret"]!.GetValue<string>().Should().Be(OptionsSettingCategory<DemoOptions>.MaskedValue);
        demo["nested"]!["url"]!.GetValue<string>().Should().Be("https://example.test");
    }

    [Fact]
    public async Task GetSettings_ReadOnlyCategory_ReturnsFieldDescriptionsFromDatabase()
    {
        _db.Set<SystemSettingFieldDescription>().AddRange(
            new SystemSettingFieldDescription { CategoryCode = "demo", FieldPath = "limit", Description = "上限說明" },
            new SystemSettingFieldDescription { CategoryCode = "other", FieldPath = "limit", Description = "其他類別" });
        await _db.SaveChangesAsync();
        SetActiveModules([.. AllModules, DemoModule]);

        var result = await CreateSut().GetSettingsAsync("demo");

        result.FieldDescriptions.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, string>("limit", "上限說明"));
    }

    [Fact]
    public async Task GetSettings_EditableCategory_ReturnsNoFieldDescriptions()
    {
        _db.Set<SystemSettingFieldDescription>().Add(
            new SystemSettingFieldDescription { CategoryCode = "branding", FieldPath = "x", Description = "不應回傳" });
        await _db.SaveChangesAsync();

        var result = await CreateSut().GetSettingsAsync("branding");

        result.FieldDescriptions.Should().BeEmpty();
    }

    private SystemSettingFieldDescriptionSeeder CreateSeeder()
    {
        var services = new ServiceCollection();
        services.AddSingleton<DbContext>(_db);
        var scopeFactory = services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        return new SystemSettingFieldDescriptionSeeder(scopeFactory, TimeProvider.System, NullLogger<SystemSettingFieldDescriptionSeeder>.Instance);
    }

    [Fact]
    public async Task SeedMenuCategory_ExposesBothSwitches_WithDescriptions()
    {
        var category = new OptionsSettingCategory<SGSFramework.AuthTokenBucket.Configurations.SeedMenuOptions>(
            new TestOptionsMonitor<SGSFramework.AuthTokenBucket.Configurations.SeedMenuOptions>(new() { Enabled = false }),
            "seed-menu", "選單種子", null, SGSFramework.AuthTokenBucket.Configurations.SeedMenuOptions.SectionName);

        var effective = (await category.GetEffectiveAsync())!.AsObject();

        effective["enabled"]!.GetValue<bool>().Should().BeFalse();
        effective["flattenSinglePageGroups"]!.GetValue<bool>().Should().BeTrue();
        effective.Select(p => $"seed-menu:{p.Key}").Should().OnlyContain(k => SystemSettingFieldDescriptionDefaults.All.ContainsKey(k));
    }

    [Fact]
    public async Task DescriptionSeeder_EmptyTable_InsertsAllDefaults()
    {
        await CreateSeeder().StartAsync(CancellationToken.None);

        var rows = await _db.Set<SystemSettingFieldDescription>().AsNoTracking().ToListAsync();
        rows.Should().HaveCount(SystemSettingFieldDescriptionDefaults.All.Count);
        rows.Should().Contain(r => r.CategoryCode == "cors" && r.FieldPath == "allowedOrigins" && r.Description.Contains("跨域"));
        rows.Should().Contain(r => r.CategoryCode == "encryption" && r.FieldPath == "strategies.*.keyAlias");
        rows.Should().OnlyContain(r => r.Description.Length <= SystemSettingFieldDescriptionConfiguration.MaxDescriptionLength);
    }

    [Fact]
    public async Task DescriptionSeeder_CustomizedRowKept_StaleRowUpdated_AndRerunIsIdempotent()
    {
        _db.Set<SystemSettingFieldDescription>().AddRange(
            new SystemSettingFieldDescription { CategoryCode = "cors", FieldPath = "allowedOrigins", Description = "人工自訂", IsCustomized = true },
            new SystemSettingFieldDescription { CategoryCode = "hms", FieldPath = "baseUrl", Description = "舊文字", IsCustomized = false });
        await _db.SaveChangesAsync();

        var seeder = CreateSeeder();
        await seeder.StartAsync(CancellationToken.None);
        await seeder.StartAsync(CancellationToken.None);

        var rows = await _db.Set<SystemSettingFieldDescription>().AsNoTracking().ToListAsync();
        rows.Should().HaveCount(SystemSettingFieldDescriptionDefaults.All.Count);
        rows.Single(r => r.CategoryCode == "cors" && r.FieldPath == "allowedOrigins").Description.Should().Be("人工自訂");
        rows.Single(r => r.CategoryCode == "hms" && r.FieldPath == "baseUrl").Description
            .Should().Be(SystemSettingFieldDescriptionDefaults.All["hms:baseUrl"]);
    }

    [Fact]
    public async Task GetSettings_ModuleCategoryUnavailable_Throws()
    {
        SetActiveModules(); // DEMO 未載入

        var act = () => CreateSut().GetSettingsAsync("demo");

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task GetCategories_ListsOwnerSectionAndSource_AndHidesUnavailableModules()
    {
        SetActiveModules(DemoModule, BuiltInSettingCategories.PmsModule);

        var result = await CreateSut().GetCategoriesAsync();

        var demo = result.Categories.Single(c => c.Code == "demo");
        demo.OwnerModule.Should().Be(DemoModule);
        demo.ConfigSection.Should().Be("Demo");
        demo.Source.Should().Be("appsettings");
        demo.Editable.Should().BeFalse();
        demo.Fields.Single(f => f.Name == "apiKey").Sensitive.Should().BeTrue();

        var branding = result.Categories.Single(c => c.Code == SystemSettingCategories.Branding);
        branding.OwnerModule.Should().BeNull();

        var workflow = result.Categories.Single(c => c.Code == SystemSettingCategories.WorkflowGovernance);
        workflow.ConfigSection.Should().Be("PmsGovernance");
        workflow.UnavailableFields.Should().BeEquivalentTo(["dfmApprovalRequired", "dfmUseWorkflow", "rulUseWorkflow", "qtnUseWorkflow", "reqUseWorkflow"]);

        SetActiveModules(); // DEMO 與外掛審批模組全部卸載
        var after = await CreateSut().GetCategoriesAsync();
        after.Categories.Select(c => c.Code).Should().NotContain(["demo", SystemSettingCategories.WorkflowGovernance]);
    }

    [Fact]
    public async Task GetVersions_ModuleCategory_VersionZeroAndAppearsOnlyWhenActive()
    {
        SetActiveModules(DemoModule);
        (await CreateSut().GetVersionsAsync()).Versions["demo"].Version.Should().Be(0);

        SetActiveModules();
        (await CreateSut().GetVersionsAsync()).Versions.Keys.Should().NotContain("demo");
    }

    [Fact]
    public async Task UpdateHealth_AppliesToLiveOptions_WritesChangeLogAndRow()
    {
        var result = await CreateSut().UpdateHealthAsync(new HealthSettingsDto
        {
            ProbeTimeoutSeconds = 10,
            CacheSeconds = 0,
            RateLimitPerMinute = 600,
            DisabledProbes = ["LogDb", "logdb", " DataProtectionKeys "]
        }, "127.0.0.1");

        _healthOptions.ProbeTimeoutSeconds.Should().Be(10);
        _healthOptions.CacheSeconds.Should().Be(0);
        _healthOptions.RateLimitPerMinute.Should().Be(600);
        _healthOptions.DisabledProbes.Should().BeEquivalentTo(["DataProtectionKeys", "LogDb"]);
        result.DisabledProbes.Should().HaveCount(2);
        (await _db.Set<SystemSetting>().CountAsync(s => s.Key == SystemSettingKeys.Health)).Should().Be(1);
        (await _db.Set<SystemSettingChangeLog>().CountAsync(l => l.SettingKey == "Health")).Should().Be(1);
        await _notifier.Received(1).BroadcastAsync(SystemSettingKeys.ChangedReason, SystemSettingCategories.Health, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UpdateHealth_BackToDefaults_RemovesCustomRow()
    {
        var sut = CreateSut();
        await sut.UpdateHealthAsync(new HealthSettingsDto { ProbeTimeoutSeconds = 9, CacheSeconds = 5, RateLimitPerMinute = 120 }, null);
        (await _db.Set<SystemSetting>().CountAsync(s => s.Key == SystemSettingKeys.Health)).Should().Be(1);

        await sut.UpdateHealthAsync(_healthRuntime.Defaults, null);

        (await _db.Set<SystemSetting>().CountAsync(s => s.Key == SystemSettingKeys.Health)).Should().Be(0);
        _healthOptions.ProbeTimeoutSeconds.Should().Be(3);
    }

    [Theory]
    [InlineData(0, 5, 120)]
    [InlineData(61, 5, 120)]
    [InlineData(3, -1, 120)]
    [InlineData(3, 61, 120)]
    [InlineData(3, 5, 9)]
    [InlineData(3, 5, 6001)]
    public async Task UpdateHealth_OutOfRange_ThrowsAndLeavesOptionsUnchanged(int timeout, int cache, int limit)
    {
        var act = () => CreateSut().UpdateHealthAsync(new HealthSettingsDto { ProbeTimeoutSeconds = timeout, CacheSeconds = cache, RateLimitPerMinute = limit }, null);

        await act.Should().ThrowAsync<ArgumentException>();
        _healthOptions.ProbeTimeoutSeconds.Should().Be(3);
        (await _db.Set<SystemSetting>().CountAsync(s => s.Key == SystemSettingKeys.Health)).Should().Be(0);
    }

    [Fact]
    public async Task UpdateHealth_BlankProbeName_Throws()
    {
        var act = () => CreateSut().UpdateHealthAsync(new HealthSettingsDto { DisabledProbes = ["  "] }, null);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task GetCategories_ContainsEditableHealthCategory()
    {
        var health = (await CreateSut().GetCategoriesAsync()).Categories.Single(c => c.Code == SystemSettingCategories.Health);

        health.Editable.Should().BeTrue();
        health.ConfigSection.Should().Be("Health");
        health.Source.Should().Be("appsettings+database");
    }

    [Fact]
    public async Task GetSettings_ReadOnlyCategory_ReturnsMaskedEffectiveValues()
    {
        SetActiveModules(DemoModule);

        var result = await CreateSut().GetSettingsAsync("demo");

        result.Effective.Should().NotBeNull();
        result.Effective!["name"]!.GetValue<string>().Should().Be("demo");
        result.Effective["apiKey"]!.GetValue<string>().Should().Be(OptionsSettingCategory<DemoOptions>.MaskedValue);
    }

    [Fact]
    public async Task GetSettings_EditableCategory_HasNoEffectiveValues()
    {
        (await CreateSut().GetSettingsAsync(SystemSettingCategories.Health)).Effective.Should().BeNull();
    }

    [Fact]
    public async Task SeedAdminOptions_PasswordIsMasked()
    {
        var seed = new OptionsSettingCategory<SGSFramework.Identity.Options.SeedAdminOptions>(
            new TestOptionsMonitor<SGSFramework.Identity.Options.SeedAdminOptions>(new() { Password = "p@ss-value" }), "seed-admin", "初始管理員", null, "SeedAdmin");

        (await seed.GetEffectiveAsync())!["password"]!.GetValue<string>().Should().Be(OptionsSettingCategory<SGSFramework.Identity.Options.SeedAdminOptions>.MaskedValue);
    }
}
