using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using SGS.Modules.FMS.Application.Auditing;
using SGS.Modules.FMS.Application.Services;
using SGS.Modules.FMS.Infrastructure.Dbcontexts;
using SGS.Modules.FMS.Infrastructure.Entities;
using SGS.Modules.FMS.Infrastructure.Options;
using SGS.Modules.FMS.Infrastructure.Storage;
using SGSFramework.Core.Abstractions.Identities;
using SGSFramework.Core.FileManagement;
using Xunit;

namespace SGS.Modules.FMS.Tests;

/// <summary>虛擬檔案目錄維護與儲存體一致性（孤兒 / 遺失）</summary>
public sealed class FileFolderAndConsistencyTests : IDisposable
{
    private readonly TempDirectory _root = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero));
    private readonly FMSDbContext _db = new(new DbContextOptionsBuilder<FMSDbContext>().UseInMemoryDatabase("fms-folders-" + Guid.NewGuid().ToString("N")).Options);
    private readonly FileSystemStorageProvider _provider;
    private readonly Auditor _auditor = new();
    private readonly FileFolderService _folders;
    private readonly StorageConsistencyService _consistency;
    private readonly FileManagementOptions _options;

    public FileFolderAndConsistencyTests()
    {
        _provider = new FileSystemStorageProvider(StorageTarget.LocalPrivate, _root.Path, 64 * 1024, NullLogger.Instance);
        _options = new FileManagementOptions
        {
            Enabled = true,
            Categories =
            {
                ["General"] = new FileCategoryOptions { Target = StorageTarget.LocalPrivate, AllowGenericApi = true },
                ["pms-contract"] = new FileCategoryOptions { Target = StorageTarget.LocalPrivate, Container = "pms-contracts", AllowGenericApi = false }
            }
        };
        var monitor = new TestOptionsMonitor<FileManagementOptions>(_options);
        _folders = new FileFolderService(_db, monitor, _auditor, new FakeUser(), _time, NullLogger<FileFolderService>.Instance);
        _consistency = new StorageConsistencyService(_db, new Factory(_provider), monitor, _auditor, _time, NullLogger<StorageConsistencyService>.Instance);
    }

    public void Dispose()
    {
        _db.Dispose();
        _root.Dispose();
    }

    private FileMetadata AddFile(string category = "General", string container = "private", string? key = null, DateTimeOffset? purged = null, bool deleted = false)
    {
        var f = new FileMetadata
        {
            OriginalFileName = "a.pdf", Extension = ".pdf", ContentType = "application/pdf", Sha256 = new string('a', 64),
            Category = category, StorageTarget = StorageTarget.LocalPrivate, ContainerName = container, CreatedBy = "t", FileSize = 10, StoredSize = 10,
            IsDeleted = deleted, PurgedAtUtc = purged
        };
        f.StoredKey = key ?? $"2026/12/{f.Id:N}.sgse";
        _db.FileMetadatas.Add(f);
        _db.SaveChanges();
        return f;
    }

    private async Task PutObjectAsync(string container, string key, int size = 10, TimeSpan? age = null)
    {
        await _provider.UploadAsync(container, key, new MemoryStream(new byte[size]), "application/octet-stream");
        var path = _provider.ResolvePath(container, key);
        File.SetLastWriteTimeUtc(path, _time.GetUtcNow().UtcDateTime - (age ?? TimeSpan.FromDays(2)));
    }

    // ===== 目錄 =====

    [Fact]
    public async Task Create_builds_paths_and_rejects_duplicates_and_bad_names()
    {
        var root = await _folders.CreateAsync(null, "合約");
        var child = await _folders.CreateAsync(root.Id, "2026");

        child.Path.Should().Be("合約/2026");
        (await _folders.ListAsync()).Select(x => x.Path).Should().Equal("合約", "合約/2026");

        (await FluentActions.Awaiting(() => _folders.CreateAsync(null, "合約")).Should().ThrowAsync<FileRejectedException>()).Which.StatusCode.Should().Be(409);
        foreach (var bad in new[] { "", "  ", "a/b", "a\\b", "..", ".", "a:b", new string('x', 101) })
            await FluentActions.Awaiting(() => _folders.CreateAsync(null, bad)).Should().ThrowAsync<FileRejectedException>();
        (await FluentActions.Awaiting(() => _folders.CreateAsync(Guid.NewGuid(), "x")).Should().ThrowAsync<FileRejectedException>()).Which.StatusCode.Should().Be(404);
    }

    [Fact]
    public async Task Depth_is_limited()
    {
        Guid? parent = null;
        for (var i = 0; i < FileFolderService.MaxDepth; i++) parent = (await _folders.CreateAsync(parent, $"L{i}")).Id;

        await FluentActions.Awaiting(() => _folders.CreateAsync(parent, "too-deep")).Should().ThrowAsync<FileRejectedException>();
    }

    [Fact]
    public async Task Rename_updates_descendant_paths_and_rejects_conflicts()
    {
        var a = await _folders.CreateAsync(null, "A");
        var b = await _folders.CreateAsync(a.Id, "B");
        await _folders.CreateAsync(b.Id, "C");
        await _folders.CreateAsync(null, "Other");

        await _folders.RenameAsync(a.Id, "Renamed");

        (await _folders.ListAsync()).Select(x => x.Path).Should().BeEquivalentTo("Other", "Renamed", "Renamed/B", "Renamed/B/C");
        (await FluentActions.Awaiting(() => _folders.RenameAsync(a.Id, "Other")).Should().ThrowAsync<FileRejectedException>()).Which.StatusCode.Should().Be(409);
        // 同名不重複建立例外
        (await _folders.RenameAsync(a.Id, "Renamed")).Path.Should().Be("Renamed");
    }

    [Fact]
    public async Task Move_files_respects_generic_api_categories_and_delete_requires_empty()
    {
        var folder = await _folders.CreateAsync(null, "整理");
        var normal = AddFile();
        var business = AddFile(category: "pms-contract", container: "pms-contracts");
        var deleted = AddFile(deleted: true);

        var result = await _folders.MoveFilesAsync(folder.Id, [normal.Id, business.Id, deleted.Id, Guid.NewGuid()]);

        result.Moved.Should().Be(1);
        result.Skipped.Should().Be(3);
        (await _db.FileMetadatas.FindAsync(normal.Id))!.FolderId.Should().Be(folder.Id);
        (await _db.FileMetadatas.FindAsync(business.Id))!.FolderId.Should().BeNull();
        (await _folders.ListAsync()).Single().FileCount.Should().Be(1);

        (await FluentActions.Awaiting(() => _folders.DeleteAsync(folder.Id)).Should().ThrowAsync<FileRejectedException>()).Which.StatusCode.Should().Be(409);

        await _folders.MoveFilesAsync(null, [normal.Id]);
        await _folders.DeleteAsync(folder.Id);
        (await _folders.ListAsync()).Should().BeEmpty();
        _auditor.Actions.Should().Contain(FileAccessActions.Folder);
    }

    [Fact]
    public async Task Delete_refuses_folders_with_children_and_validates_move_input()
    {
        var parent = await _folders.CreateAsync(null, "P");
        await _folders.CreateAsync(parent.Id, "C");

        (await FluentActions.Awaiting(() => _folders.DeleteAsync(parent.Id)).Should().ThrowAsync<FileRejectedException>()).Which.StatusCode.Should().Be(409);
        await FluentActions.Awaiting(() => _folders.MoveFilesAsync(parent.Id, [])).Should().ThrowAsync<FileRejectedException>();
        await FluentActions.Awaiting(() => _folders.MoveFilesAsync(Guid.NewGuid(), [Guid.NewGuid()])).Should().ThrowAsync<FileRejectedException>();
        await FluentActions.Awaiting(() => _folders.MoveFilesAsync(null, Enumerable.Range(0, 501).Select(_ => Guid.NewGuid()).ToList())).Should().ThrowAsync<FileRejectedException>();
    }

    [Fact]
    public async Task Move_folder_updates_subtree_and_keeps_files()
    {
        var a = await _folders.CreateAsync(null, "A");
        var b = await _folders.CreateAsync(a.Id, "B");
        await _folders.CreateAsync(b.Id, "C");
        var target = await _folders.CreateAsync(null, "Target");
        var file = AddFile();
        await _folders.MoveFilesAsync(b.Id, [file.Id]);

        var moved = await _folders.MoveFolderAsync(b.Id, target.Id);

        moved.Path.Should().Be("Target/B");
        (await _folders.ListAsync()).Select(x => x.Path).Should().BeEquivalentTo("A", "Target", "Target/B", "Target/B/C");
        (await _db.FileMetadatas.FindAsync(file.Id))!.FolderId.Should().Be(b.Id);

        // 移回最上層
        (await _folders.MoveFolderAsync(b.Id, null)).Path.Should().Be("B");
        (await _folders.ListAsync()).Select(x => x.Path).Should().Contain("B/C");
    }

    [Fact]
    public async Task Move_folder_rejects_cycles_conflicts_and_too_deep()
    {
        var a = await _folders.CreateAsync(null, "A");
        var child = await _folders.CreateAsync(a.Id, "Child");
        var other = await _folders.CreateAsync(null, "Other");
        await _folders.CreateAsync(other.Id, "Child"); // Other/Child 已存在

        await FluentActions.Awaiting(() => _folders.MoveFolderAsync(a.Id, a.Id)).Should().ThrowAsync<FileRejectedException>();
        await FluentActions.Awaiting(() => _folders.MoveFolderAsync(a.Id, child.Id)).Should().ThrowAsync<FileRejectedException>();
        (await FluentActions.Awaiting(() => _folders.MoveFolderAsync(child.Id, other.Id)).Should().ThrowAsync<FileRejectedException>()).Which.StatusCode.Should().Be(409);
        (await FluentActions.Awaiting(() => _folders.MoveFolderAsync(a.Id, Guid.NewGuid())).Should().ThrowAsync<FileRejectedException>()).Which.StatusCode.Should().Be(404);

        // 搬移後整棵子樹會超過深度上限
        Guid? parent = null;
        for (var i = 0; i < FileFolderService.MaxDepth - 1; i++) parent = (await _folders.CreateAsync(parent, $"L{i}")).Id;
        await FluentActions.Awaiting(() => _folders.MoveFolderAsync(a.Id, parent)).Should().ThrowAsync<FileRejectedException>();

        // 同一位置不變更
        (await _folders.MoveFolderAsync(a.Id, null)).Path.Should().Be("A");
    }

    // ===== 儲存體一致性 =====

    [Fact]
    public async Task Scan_reports_orphans_missing_and_recent_objects()
    {
        var present = AddFile(key: "2026/12/present.sgse");
        var missing = AddFile(key: "2026/12/missing.sgse");
        var purged = AddFile(key: "2026/12/purged.sgse", purged: _time.GetUtcNow());
        await PutObjectAsync("private", present.StoredKey);
        await PutObjectAsync("private", "2026/12/orphan.sgse", size: 25);
        await PutObjectAsync("private", "2026/12/purged.sgse"); // 紀錄已清除但實體殘留 → 孤兒
        await PutObjectAsync("private", "2026/12/uploading.sgse", age: TimeSpan.FromMinutes(1)); // 寬限內 → 不算孤兒

        var result = await _consistency.ScanAsync(StorageTarget.LocalPrivate, 1000, 60);

        var report = result.Containers.Single(c => c.Container == "private");
        report.Error.Should().BeNull();
        report.OrphanCount.Should().Be(2);
        report.OrphanBytes.Should().Be(35);
        report.RecentUnknown.Should().Be(1);
        report.MissingCount.Should().Be(1);
        report.MissingSamples.Single().FileId.Should().Be(missing.Id);
        report.DbFiles.Should().Be(2); // present + missing（purged 不算）
        report.Truncated.Should().BeFalse();
        _ = purged;
    }

    [Fact]
    public async Task Scan_truncation_skips_missing_detection()
    {
        AddFile(key: "2026/12/missing.sgse");
        for (var i = 0; i < 101; i++) await PutObjectAsync("private", $"2026/12/o{i}.sgse");

        var report = (await _consistency.ScanAsync(StorageTarget.LocalPrivate, 100, 60)).Containers.Single(c => c.Container == "private");

        report.Truncated.Should().BeTrue();
        report.MissingCount.Should().Be(0);
    }

    [Fact]
    public async Task Clean_orphans_dry_run_then_delete_only_old_unknown_objects()
    {
        var keep = AddFile(key: "2026/12/keep.sgse");
        await PutObjectAsync("private", keep.StoredKey);
        await PutObjectAsync("private", "2026/12/orphan1.sgse");
        await PutObjectAsync("private", "2026/12/orphan2.sgse");
        await PutObjectAsync("private", "2026/12/fresh.sgse", age: TimeSpan.FromMinutes(2));

        var dry = await _consistency.CleanOrphansAsync(StorageTarget.LocalPrivate, "private", 60, 100, dryRun: true);
        dry.Found.Should().Be(2);
        dry.Deleted.Should().Be(2);
        (await _provider.ExistsAsync("private", "2026/12/orphan1.sgse")).Should().BeTrue();

        var real = await _consistency.CleanOrphansAsync(StorageTarget.LocalPrivate, "private", 60, 100, dryRun: false);

        real.Deleted.Should().Be(2);
        (await _provider.ExistsAsync("private", "2026/12/orphan1.sgse")).Should().BeFalse();
        (await _provider.ExistsAsync("private", "2026/12/orphan2.sgse")).Should().BeFalse();
        (await _provider.ExistsAsync("private", keep.StoredKey)).Should().BeTrue();
        (await _provider.ExistsAsync("private", "2026/12/fresh.sgse")).Should().BeTrue();
        _auditor.Actions.Should().Contain(FileAccessActions.StorageMaintenance);
    }

    [Fact]
    public async Task Clean_orphans_respects_max_delete_and_refuses_unknown_container()
    {
        for (var i = 0; i < 5; i++) await PutObjectAsync("private", $"2026/12/o{i}.sgse");
        AddFile(key: "2026/12/anchor.sgse"); // 讓 private 成為已知容器

        var limited = await _consistency.CleanOrphansAsync(StorageTarget.LocalPrivate, "private", 60, maxDelete: 2, dryRun: false);
        limited.Deleted.Should().Be(2);
        limited.Truncated.Should().BeTrue();

        (await FluentActions.Awaiting(() => _consistency.CleanOrphansAsync(StorageTarget.LocalPrivate, "somebody-elses-bucket", 60, 10, false))
            .Should().ThrowAsync<FileRejectedException>()).Which.StatusCode.Should().Be(400);
    }

    [Fact]
    public async Task Grace_period_has_a_floor()
    {
        AddFile(key: "2026/12/anchor.sgse");
        await PutObjectAsync("private", "2026/12/young.sgse", age: TimeSpan.FromMinutes(5));

        var result = await _consistency.CleanOrphansAsync(StorageTarget.LocalPrivate, "private", graceMinutes: 0, maxDelete: 10, dryRun: false);

        result.Deleted.Should().Be(0); // 即使要求 0 分鐘，仍至少等待 10 分鐘
        (await _provider.ExistsAsync("private", "2026/12/young.sgse")).Should().BeTrue();
    }

    [Fact]
    public async Task List_returns_empty_for_missing_container_and_relative_keys()
    {
        var none = new List<StorageObjectInfo>();
        await foreach (var o in _provider.ListAsync("nothing")) none.Add(o);
        none.Should().BeEmpty();

        await PutObjectAsync("c1", "a/b/file.bin", size: 7);
        var found = new List<StorageObjectInfo>();
        await foreach (var o in _provider.ListAsync("c1")) found.Add(o);
        found.Should().ContainSingle().Which.Should().Match<StorageObjectInfo>(x => x.Key == "a/b/file.bin" && x.Size == 7);
    }

    private sealed class Factory(IStorageProvider provider) : IStorageFactory
    {
        public IStorageProvider GetProvider(StorageTarget target) => provider;
        public string GetDefaultContainer(StorageTarget target) => "private";
    }

    private sealed class Auditor : IFileAccessAuditor
    {
        public List<string> Actions { get; } = [];

        public ValueTask RecordAsync(string action, bool isSuccess, Guid? fileId = null, string? category = null, string? detail = null, CancellationToken cancellationToken = default)
        {
            Actions.Add(action);
            return ValueTask.CompletedTask;
        }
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
