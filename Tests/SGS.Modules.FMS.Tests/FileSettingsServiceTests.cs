using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using SGS.Modules.FMS.Application.Services;
using SGS.Modules.FMS.Infrastructure.Dbcontexts;
using SGS.Modules.FMS.Infrastructure.Entities;
using SGS.Modules.FMS.Infrastructure.Options;
using SGS.Modules.FMS.Infrastructure.Storage;
using SGSFramework.Core.Abstractions.Identities;
using SGSFramework.Core.FileManagement;
using Xunit;

namespace SGS.Modules.FMS.Tests;

/// <summary>檔案管理配置：驗證、儲存、即時生效（IOptionsMonitor / 儲存體工廠）、機密沿用、儲存位置保護、異動紀錄與多節點載入</summary>
public sealed class FileSettingsServiceTests : IDisposable
{
    private readonly TempDirectory _rootA = new();
    private readonly TempDirectory _rootB = new();
    private readonly string _dbName = "fms-settings-" + Guid.NewGuid().ToString("N");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 5, 8, 0, 0, TimeSpan.Zero));
    private readonly ServiceProvider _provider;
    private readonly FileSettingsRuntime _runtime;
    private readonly IOptionsMonitor<FileManagementOptions> _monitor;
    private readonly StorageFactory _storage;
    private readonly FMSDbContext _db;
    private readonly FileSettingsService _service;

    public FileSettingsServiceTests()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["FileManagement:Enabled"] = "true",
            ["FileManagement:Targets:LocalPrivate:Provider"] = "FileSystem",
            ["FileManagement:Targets:LocalPrivate:RootPath"] = _rootA.Path,
            ["FileManagement:Targets:LocalPrivate:DefaultContainer"] = "private",
            ["FileManagement:Targets:CloudPublic:Provider"] = "FileSystem",
            ["FileManagement:Targets:CloudPublic:RootPath"] = _rootB.Path,
            ["FileManagement:Targets:CloudPublic:DefaultContainer"] = "public",
            ["FileManagement:Targets:CloudPublic:S3:AccessKey"] = "AK-SECRET",
            ["FileManagement:Targets:CloudPublic:S3:SecretKey"] = "SK-SECRET",
            ["FileManagement:Categories:General:Target"] = "LocalPrivate",
            ["FileManagement:Categories:Report:Target"] = "LocalPrivate"
        }).Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging();
        services.AddOptions<FileManagementOptions>().Bind(configuration.GetSection(FileManagementOptions.SectionName));
        services.AddSingleton<IFileCategoryContributor, FakeContributor>();
        services.AddSingleton<ModuleFileCategories>();
        services.AddSingleton<IConfigureOptions<FileManagementOptions>>(sp => sp.GetRequiredService<ModuleFileCategories>());
        services.AddSingleton<FileSettingsRuntime>();
        services.AddSingleton<IPostConfigureOptions<FileManagementOptions>>(sp => sp.GetRequiredService<FileSettingsRuntime>());
        services.AddSingleton<IOptionsChangeTokenSource<FileManagementOptions>>(sp => sp.GetRequiredService<FileSettingsRuntime>());
        services.AddSingleton<StorageFactory>();
        _provider = services.BuildServiceProvider();

        _runtime = _provider.GetRequiredService<FileSettingsRuntime>();
        _monitor = _provider.GetRequiredService<IOptionsMonitor<FileManagementOptions>>();
        _storage = _provider.GetRequiredService<StorageFactory>();

        _db = new FMSDbContext(new DbContextOptionsBuilder<FMSDbContext>().UseInMemoryDatabase(_dbName).Options);
        _service = new FileSettingsService(_db, _runtime, _monitor, new FakeEnv(), new FakeUser(), _time, NullLoggerFactory.Instance, NullLogger<FileSettingsService>.Instance);
    }

    public void Dispose()
    {
        _db.Dispose();
        _storage.Dispose();
        _provider.Dispose();
        _rootA.Dispose();
        _rootB.Dispose();
    }

    private async Task<FileSettingsDocument> EffectiveAsync() => (await _service.GetAsync()).Effective;

    [Fact]
    public async Task Initial_view_is_baseline_and_not_customized_and_secrets_are_only_flagged()
    {
        var view = await _service.GetAsync();

        view.IsCustomized.Should().BeFalse();
        view.Effective.ToJson().Should().Be(view.Baseline.ToJson());
        view.Secrets[StorageTarget.CloudPublic].S3KeysConfigured.Should().BeTrue();
        view.Secrets[StorageTarget.LocalPrivate].S3KeysConfigured.Should().BeFalse();
        JsonSerializer.Serialize(view, FileSettingsDocument.JsonOptions).Should().NotContain("SECRET");
    }

    private sealed class FakeContributor : IFileCategoryContributor
    {
        public string ModuleName => "PMS";

        public IReadOnlyCollection<FileCategoryDefinition> GetCategories() =>
            [new("pms-contract", "pms-contracts", [".pdf"], 1024)];
    }

    [Fact]
    public async Task Module_categories_are_merged_but_not_part_of_the_editable_document()
    {
        _monitor.CurrentValue.Categories.Should().ContainKey("pms-contract");

        var view = await _service.GetAsync();
        view.Effective.Categories.Should().NotContainKey("pms-contract");
        view.ModuleCategories.Should().ContainSingle(x => x.Code == "pms-contract" && x.ModuleName == "PMS");

        // 儲存自訂配置後，模組分類仍在生效組態中，且不受影響
        var doc = view.Effective;
        doc.Purge.RetentionDays = 9;
        await _service.SaveAsync(doc, false);
        _monitor.CurrentValue.Categories.Should().ContainKey("pms-contract");
        _monitor.CurrentValue.Categories["pms-contract"].MaxFileSizeBytes.Should().Be(1024);
        _monitor.CurrentValue.Categories["pms-contract"].AllowGenericApi.Should().BeFalse();
    }

    [Fact]
    public async Task Saving_a_module_owned_category_is_rejected()
    {
        var doc = await EffectiveAsync();
        doc.Categories["pms-contract"] = new FileSettingsDocument.CategorySettings { Target = StorageTarget.LocalPrivate };

        var act = () => _service.SaveAsync(doc, false);

        (await act.Should().ThrowAsync<FileRejectedException>()).Which.Message.Should().Contain("pms-contract");
    }

    [Fact]
    public async Task Saved_settings_take_effect_immediately_and_are_logged()
    {
        var doc = await EffectiveAsync();
        doc.Purge.RetentionDays = 7;
        doc.Categories["Report"].ViewOnly = true;
        doc.Categories["Invoice"] = new FileSettingsDocument.CategorySettings { Target = StorageTarget.CloudPublic, Encrypt = false };

        var view = await _service.SaveAsync(doc, acknowledgeStorageChange: false);

        view.IsCustomized.Should().BeTrue();
        view.UpdatedBy.Should().Be("tester");
        _monitor.CurrentValue.Purge.RetentionDays.Should().Be(7);
        _monitor.CurrentValue.Categories["Report"].ViewOnly.Should().BeTrue();
        _monitor.CurrentValue.Categories.Should().ContainKey("Invoice");

        var history = await _service.SearchChangeLogsAsync(1, 10);
        history.TotalCount.Should().Be(1);
        history.Items[0].Action.Should().Be("Update");
        history.Items[0].Summary.Should().Contain("purge.retentionDays：30 → 7").And.Contain("categories.Report.viewOnly");
    }

    [Fact]
    public async Task Saving_values_equal_to_baseline_removes_the_override()
    {
        var doc = await EffectiveAsync();
        doc.Purge.RetentionDays = 7;
        await _service.SaveAsync(doc, false);

        doc.Purge.RetentionDays = 30;
        var view = await _service.SaveAsync(doc, false);

        view.IsCustomized.Should().BeFalse();
        (await _db.FileSettings.CountAsync()).Should().Be(0);
        _monitor.CurrentValue.Purge.RetentionDays.Should().Be(30);
        (await _service.SearchChangeLogsAsync(1, 10)).Items.Select(x => x.Action).Should().Contain("Reset");
    }

    [Fact]
    public async Task Reset_returns_to_baseline()
    {
        var doc = await EffectiveAsync();
        doc.MaxFileSizeBytes = 5 * 1024 * 1024;
        doc.Upload.MaxInMemoryBufferBytes = 1024 * 1024;
        await _service.SaveAsync(doc, false);
        _monitor.CurrentValue.MaxFileSizeBytes.Should().Be(5 * 1024 * 1024);

        var view = await _service.ResetAsync();

        view.IsCustomized.Should().BeFalse();
        _monitor.CurrentValue.MaxFileSizeBytes.Should().Be(100L * 1024 * 1024);
    }

    [Fact]
    public async Task Invalid_settings_are_rejected_without_changing_anything()
    {
        var doc = await EffectiveAsync();
        doc.Categories["Report"].Target = StorageTarget.CloudPublic;
        doc.Targets.Remove(StorageTarget.CloudPublic);

        var act = () => _service.SaveAsync(doc, false);

        (await act.Should().ThrowAsync<FileRejectedException>()).Which.StatusCode.Should().Be(400);
        (await _db.FileSettings.CountAsync()).Should().Be(0);
        _monitor.CurrentValue.Categories["Report"].Target.Should().Be(StorageTarget.LocalPrivate);
    }

    [Theory]
    [InlineData("bad code")]
    [InlineData("../x")]
    public async Task Invalid_category_codes_are_rejected(string code)
    {
        var doc = await EffectiveAsync();
        doc.Categories[code] = new FileSettingsDocument.CategorySettings();

        var act = () => _service.SaveAsync(doc, false);

        await act.Should().ThrowAsync<FileRejectedException>();
    }

    [Fact]
    public async Task Dangerous_extensions_and_oversize_category_limits_are_rejected()
    {
        var doc = await EffectiveAsync();
        doc.Categories["Report"].AllowedExtensions = ["pdf", "exe"];
        (await FluentActions.Awaiting(() => _service.SaveAsync(doc, false)).Should().ThrowAsync<FileRejectedException>()).Which.Message.Should().Contain("高風險");

        doc.Categories["Report"].AllowedExtensions = ["pdf"];
        doc.Categories["Report"].MaxFileSizeBytes = doc.MaxFileSizeBytes + 1;
        await FluentActions.Awaiting(() => _service.SaveAsync(doc, false)).Should().ThrowAsync<FileRejectedException>();
    }

    [Fact]
    public async Task Extensions_are_normalized()
    {
        var doc = await EffectiveAsync();
        doc.Categories["Report"].AllowedExtensions = [" PDF ", ".Docx", "pdf"];

        await _service.SaveAsync(doc, false);

        _monitor.CurrentValue.Categories["Report"].AllowedExtensions.Should().Equal(".pdf", ".docx");
    }

    [Fact]
    public async Task Switching_a_target_to_s3_keeps_secrets_from_configuration_and_never_stores_them()
    {
        var doc = await EffectiveAsync();
        doc.Targets[StorageTarget.CloudPublic].Provider = StorageProviderKind.S3;
        doc.Targets[StorageTarget.CloudPublic].S3.ServiceUrl = "http://localhost:9100";

        await _service.SaveAsync(doc, false);

        _monitor.CurrentValue.Targets[StorageTarget.CloudPublic].S3.AccessKey.Should().Be("AK-SECRET");
        _monitor.CurrentValue.Targets[StorageTarget.CloudPublic].S3.SecretKey.Should().Be("SK-SECRET");
        (await _db.FileSettings.SingleAsync()).Value.Should().NotContain("SECRET");
    }

    [Fact]
    public async Task Switching_to_s3_without_keys_is_rejected()
    {
        var doc = await EffectiveAsync();
        doc.Targets[StorageTarget.LocalPrivate].Provider = StorageProviderKind.S3;

        var act = () => _service.SaveAsync(doc, false);

        (await act.Should().ThrowAsync<FileRejectedException>()).Which.Message.Should().Contain("AccessKey");
    }

    [Fact]
    public async Task Moving_a_target_that_holds_files_requires_acknowledgement()
    {
        _db.FileMetadatas.Add(new FileMetadata
        {
            OriginalFileName = "a.pdf", Extension = ".pdf", ContentType = "application/pdf", Sha256 = new string('a', 64),
            Category = "General", StorageTarget = StorageTarget.LocalPrivate, ContainerName = "private", StoredKey = "2026/12/x.sgse", CreatedBy = "u"
        });
        await _db.SaveChangesAsync();

        using var other = new TempDirectory();
        var doc = await EffectiveAsync();
        doc.Targets[StorageTarget.LocalPrivate].RootPath = other.Path;

        var blocked = () => _service.SaveAsync(doc, false);
        (await blocked.Should().ThrowAsync<FileRejectedException>()).Which.StatusCode.Should().Be(409);
        _monitor.CurrentValue.Targets[StorageTarget.LocalPrivate].RootPath.Should().Be(_rootA.Path);

        await _service.SaveAsync(doc, acknowledgeStorageChange: true);
        _monitor.CurrentValue.Targets[StorageTarget.LocalPrivate].RootPath.Should().Be(other.Path);
    }

    [Fact]
    public async Task Removing_a_target_that_holds_files_is_always_refused()
    {
        _db.FileMetadatas.Add(new FileMetadata
        {
            OriginalFileName = "a.pdf", Extension = ".pdf", ContentType = "application/pdf", Sha256 = new string('a', 64),
            Category = "General", StorageTarget = StorageTarget.CloudPublic, ContainerName = "public", StoredKey = "2026/12/y.pdf", CreatedBy = "u"
        });
        await _db.SaveChangesAsync();

        var doc = await EffectiveAsync();
        doc.Targets.Remove(StorageTarget.CloudPublic);

        await FluentActions.Awaiting(() => _service.SaveAsync(doc, true)).Should().ThrowAsync<FileRejectedException>();
    }

    [Fact]
    public async Task Storage_factory_rebuilds_drivers_after_a_save()
    {
        var before = _storage.GetProvider(StorageTarget.LocalPrivate);
        before.Should().BeOfType<FileSystemStorageProvider>();

        using var other = new TempDirectory();
        var doc = await EffectiveAsync();
        doc.Targets[StorageTarget.LocalPrivate].RootPath = other.Path;
        await _service.SaveAsync(doc, acknowledgeStorageChange: true);

        var after = _storage.GetProvider(StorageTarget.LocalPrivate);
        after.Should().NotBeSameAs(before);
        await after.UploadAsync("private", "k.bin", new MemoryStream([1, 2, 3]), "application/octet-stream");
        Directory.EnumerateFiles(other.Path, "k.bin", SearchOption.AllDirectories).Should().ContainSingle();
    }

    [Fact]
    public async Task Test_target_round_trips_a_probe_object_and_cleans_up()
    {
        using var probeRoot = new TempDirectory();
        var settings = (await EffectiveAsync()).Targets[StorageTarget.LocalPrivate];
        settings.RootPath = probeRoot.Path;

        var result = await _service.TestTargetAsync(StorageTarget.LocalPrivate, settings);

        result.Success.Should().BeTrue(result.Message);
        Directory.EnumerateFiles(probeRoot.Path, "*", SearchOption.AllDirectories).Should().BeEmpty();
        // 測試不影響生效中的配置
        _monitor.CurrentValue.Targets[StorageTarget.LocalPrivate].RootPath.Should().Be(_rootA.Path);
    }

    [Fact]
    public async Task Test_target_reports_failure_instead_of_throwing()
    {
        var settings = (await EffectiveAsync()).Targets[StorageTarget.LocalPrivate];
        settings.RootPath = "relative/path";

        var result = await _service.TestTargetAsync(StorageTarget.LocalPrivate, settings);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("RootPath");
    }

    [Fact]
    public void Document_json_round_trips_with_string_enums_under_default_web_options()
    {
        var doc = FileSettingsDocument.FromOptions(_runtime.GetBaseline());

        // 前端 / MVC 使用 Web 預設選項（不帶全域字串列舉轉換器）：列舉屬性與字典鍵皆以名稱往返
        var json = JsonSerializer.Serialize(doc, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        json.Should().Contain("\"LocalPrivate\"").And.Contain("\"FileSystem\"");

        var back = JsonSerializer.Deserialize<FileSettingsDocument>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        back!.ToJson().Should().Be(doc.ToJson());
    }

    [Fact]
    public async Task Loader_applies_database_overrides_and_reverts_when_the_row_is_gone()
    {
        var doc = await EffectiveAsync();
        doc.Purge.RetentionDays = 3;
        _db.FileSettings.Add(new FileSetting { Value = doc.ToJson(), UpdatedAtUtc = _time.GetUtcNow(), UpdatedBy = "other-node" });
        await _db.SaveChangesAsync();

        var loader = new FileSettingsLoader(_runtime, new TestDbFactory(_dbName), new FakeEnv(), NullLogger<FileSettingsLoader>.Instance);
        await loader.ReloadIfChangedAsync(CancellationToken.None);
        _monitor.CurrentValue.Purge.RetentionDays.Should().Be(3);

        _db.FileSettings.RemoveRange(_db.FileSettings);
        await _db.SaveChangesAsync();
        await loader.ReloadIfChangedAsync(CancellationToken.None);
        _monitor.CurrentValue.Purge.RetentionDays.Should().Be(30);
    }

    [Fact]
    public async Task Loader_ignores_an_invalid_override()
    {
        var doc = await EffectiveAsync();
        doc.DefaultCategory = "DoesNotExist";
        _db.FileSettings.Add(new FileSetting { Value = doc.ToJson(), UpdatedAtUtc = _time.GetUtcNow(), UpdatedBy = "x" });
        await _db.SaveChangesAsync();

        await new FileSettingsLoader(_runtime, new TestDbFactory(_dbName), new FakeEnv(), NullLogger<FileSettingsLoader>.Instance)
            .ReloadIfChangedAsync(CancellationToken.None);

        _runtime.Current.Should().BeNull();
        _monitor.CurrentValue.DefaultCategory.Should().Be("General");
    }

    private sealed class TestDbFactory(string name) : IDbContextFactory<FMSDbContext>
    {
        public FMSDbContext CreateDbContext() => new(new DbContextOptionsBuilder<FMSDbContext>().UseInMemoryDatabase(name).Options);
    }

    private sealed class FakeEnv : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    private sealed class FakeUser : ICurrentUserService
    {
        public string? UserId => "u-01";
        public Guid UserGuid => Guid.Empty;
        public string? UserName => "tester";
        public string? Email => null;
        public string? TenantId => null;
        public bool IsAuthenticated => true;
        public bool IsAdmin => false;
        public IReadOnlyList<string> Roles => [];
        public IReadOnlyList<string> Permissions => [];
        public string? GetClaimValue(string claimType) => null;
        public bool HasPermission(string permissionKey) => true;
        public Task<HashSet<string>> GetUserPermissionsAsync(CancellationToken cancellationToken = default) => Task.FromResult(new HashSet<string>());
    }
}
