using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using SGS.Modules.DFM.Application.Extensions;
using SGS.Modules.DFM.Application.Services;
using SGS.Modules.DFM.Infrastructure.Dbcontexts;
using SGS.Modules.DFM.Infrastructure.Entities;
using SGSFramework.Core.FileManagement;
using SGSFramework.Core.Paginations;
using Xunit;

namespace SGS.Modules.DFM.Tests;

/// <summary>未連結上傳清除：只刪逾期、未連結、屬 DFM 分類的檔案；FMS 以替身模擬。</summary>
public sealed class DfmOrphanUploadTests : IAsyncDisposable
{
    private readonly Dictionary<Guid, FileMetadataDto> _files = [];
    private readonly HashSet<Guid> _failDelete = [];
    private readonly List<Guid> _deleted = [];
    private ServiceProvider? _sp;
    private AsyncServiceScope _scope;

    public async ValueTask DisposeAsync()
    {
        await _scope.DisposeAsync();
        if (_sp is not null) await _sp.DisposeAsync();
    }

    private OrphanUploadService Build(string? hours, bool withFms = true)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(hours is null ? [] : new Dictionary<string, string?> { ["Dfm:OrphanUploadRetentionHours"] = hours })
            .Build();
        var services = new ServiceCollection();
        var dbName = Guid.NewGuid().ToString();
        services.AddDbContext<DFMDbContext>(o => o.UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        services.AddLogging();
        services.AddModuleDfmApplication(config);
        if (withFms) services.AddSingleton(FakeFms());
        _sp = services.BuildServiceProvider();
        _scope = _sp.CreateAsyncScope();
        return _scope.ServiceProvider.GetRequiredService<OrphanUploadService>();
    }

    private IFileManagementService FakeFms()
    {
        var fms = Substitute.For<IFileManagementService>();
        fms.SearchAsync(Arg.Any<FileQueryRequest>(), Arg.Any<FileAccessScope>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var req = ci.Arg<FileQueryRequest>();
                var filter = req.Filter!;
                var rows = _files.Values
                    .Where(f => !f.IsDeleted && f.ReferenceType == filter.ReferenceType && f.CreatedAtUtc <= filter.EndTimestamp)
                    .OrderBy(f => f.CreatedAtUtc).ToList();
                var items = rows.Skip((req.PageIndex - 1) * req.PageSize).Take(req.PageSize).ToList();
                return new PagedResult<FileMetadataDto>(items, rows.Count, req.PageIndex, req.PageSize);
            });
        fms.DeleteAsync(Arg.Any<Guid>(), Arg.Any<FileAccessScope>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var id = ci.Arg<Guid>();
                if (_failDelete.Contains(id)) throw new InvalidOperationException("storage down");
                _deleted.Add(id);
                return true;
            });
        return fms;
    }

    private Guid AddFile(DateTimeOffset createdAt, string category = DfmFileService.AttachmentCategory, string referenceType = DfmFileService.UploadReferenceType)
    {
        var id = Guid.NewGuid();
        _files[id] = new FileMetadataDto(id, "a.pdf", ".pdf", "application/pdf", 3, "00", category, StorageTarget.LocalPrivate,
            referenceType, "u-1", null, null, false, null, "u-1", createdAt);
        return id;
    }

    private async Task LinkAsync(Guid fileId)
    {
        var db = _scope.ServiceProvider.GetRequiredService<DFMDbContext>();
        db.SubmissionFiles.Add(new FormSubmissionFile
        {
            SubmissionId = Guid.NewGuid(),
            FileId = fileId,
            FieldKey = "docs",
            FileName = "a.pdf",
            ContentType = "application/pdf",
            FileSize = 3,
            CreatedAtUtc = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
    }

    private static DateTimeOffset Old => DateTimeOffset.UtcNow.AddDays(-3);

    [Fact]
    public async Task Purge_DeletesOnlyOldUnlinkedDfmUploads()
    {
        var service = Build("24");
        var orphan = AddFile(Old);
        var orphanSignature = AddFile(Old, DfmFileService.SignatureCategory);
        var linked = AddFile(Old);
        await LinkAsync(linked);
        var fresh = AddFile(DateTimeOffset.UtcNow.AddHours(-1));
        var otherCategory = AddFile(Old, "other-category");
        var otherReference = AddFile(Old, referenceType: "Other");

        var result = await service.PurgeAsync(default);

        _deleted.Should().BeEquivalentTo([orphan, orphanSignature]);
        _deleted.Should().NotContain([linked, fresh, otherCategory, otherReference]);
        result.Scanned.Should().Be(3);
        result.Orphans.Should().Be(2);
        result.Deleted.Should().Be(2);
        result.Failed.Should().Be(0);
    }

    [Fact]
    public async Task Purge_CountsFailures_AndContinues()
    {
        var service = Build("24");
        var bad = AddFile(Old);
        var good = AddFile(Old.AddMinutes(1));
        _failDelete.Add(bad);

        var result = await service.PurgeAsync(default);

        result.Failed.Should().Be(1);
        result.Deleted.Should().Be(1);
        _deleted.Should().ContainSingle().Which.Should().Be(good);
    }

    [Fact]
    public async Task Purge_ScansAcrossPages()
    {
        var service = Build("24");
        for (var i = 0; i < OrphanUploadService.PageSize + 30; i++) AddFile(Old.AddSeconds(i));

        var result = await service.PurgeAsync(default);

        result.Scanned.Should().Be(OrphanUploadService.PageSize + 30);
        result.Deleted.Should().Be(OrphanUploadService.PageSize + 30);
    }

    [Fact]
    public async Task Purge_HoursZero_DoesNothing()
    {
        var service = Build("0");
        AddFile(Old);

        var result = await service.PurgeAsync(default);

        result.RetentionHours.Should().Be(0);
        _deleted.Should().BeEmpty();
    }

    [Fact]
    public async Task Purge_WithoutFms_IsSkippedNotFailed()
    {
        var service = Build("24", withFms: false);

        var result = await service.PurgeAsync(default);

        result.Deleted.Should().Be(0);
        result.Message.Should().Contain("檔案管理模組未安裝");
    }

    [Fact]
    public async Task Purge_DefaultRetention_Is24Hours()
    {
        var service = Build(null);
        AddFile(Old);

        var result = await service.PurgeAsync(default);

        result.RetentionHours.Should().Be(24);
        result.Deleted.Should().Be(1);
    }
}
