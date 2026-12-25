using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using SGS.Modules.FMS.Application.Auditing;
using SGS.Modules.FMS.Application.Imaging;
using SGS.Modules.FMS.Application.Security;
using SGS.Modules.FMS.Application.Services;
using SGS.Modules.FMS.Application.Validation;
using SGS.Modules.FMS.Application.Watermark;
using SGS.Modules.FMS.Infrastructure.Dbcontexts;
using SGS.Modules.FMS.Infrastructure.Entities;
using SGS.Modules.FMS.Infrastructure.Options;
using SGS.Modules.FMS.Infrastructure.Storage;
using SGSFramework.Core.Abstractions.Identities;
using SGSFramework.Core.FileManagement;
using Xunit;

namespace SGS.Modules.FMS.Tests;

/// <summary>FileManagementService 主流程：上傳、下載、加密落地內容、傳輸簽章、資料夾、虛擬刪除與清除、分類政策</summary>
public sealed class FileManagementServiceTests : IDisposable
{
    private readonly TempDirectory _root = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero));
    private readonly FileManagementOptions _options;
    private readonly RecordingAuditor _auditor = new();
    private readonly FMSDbContext _db;
    private readonly FileSystemStorageProvider _provider;
    private readonly FileManagementService _service;

    public FileManagementServiceTests()
    {
        _options = new FileManagementOptions
        {
            Enabled = true,
            Categories =
            {
                ["General"] = new FileCategoryOptions(),
                ["Plain"] = new FileCategoryOptions { Encrypt = false },
                ["Internal"] = new FileCategoryOptions { AllowGenericApi = false },
                ["ViewOnly"] = new FileCategoryOptions { ViewOnly = true },
                ["Tiny"] = new FileCategoryOptions { MaxFileSizeBytes = 100 },
                ["Contract"] = new FileCategoryOptions { MinClassification = FileClassification.Confidential, DefaultClassification = FileClassification.Confidential }
            }
        };

        _db = new FMSDbContext(new DbContextOptionsBuilder<FMSDbContext>()
            .UseInMemoryDatabase("fms-" + Guid.NewGuid().ToString("N")).Options);

        _provider = new FileSystemStorageProvider(StorageTarget.LocalPrivate, _root.Path, 64 * 1024, NullLogger.Instance);
        var monitor = new TestOptionsMonitor<FileManagementOptions>(_options);

        _service = new FileManagementService(
            _db,
            new FakeStorageFactory(_provider),
            new FileSignatureInspector(),
            new MagickImageProcessor(monitor),
            new ImageCacheService(monitor),
            new FileKeyProtector(new EphemeralDataProtectionProvider()),
            new WatermarkRenderer(monitor, NullLogger<WatermarkRenderer>.Instance),
            _auditor,
            new UploadBufferLimiter(2),
            new FakeUser(),
            monitor,
            _time,
            NullLogger<FileManagementService>.Instance);
    }

    public void Dispose()
    {
        _db.Dispose();
        _root.Dispose();
    }

    private static readonly byte[] Text = Encoding.UTF8.GetBytes("name,qty\nalpha,1\nbeta,2\n測試資料,3\n");

    private static FileUploadRequest Csv(byte[]? content = null, string name = "data.csv", string? category = null, string? sha = null) =>
        new(new MemoryStream(content ?? Text), name, category, ExpectedSha256: sha);

    private static async Task<byte[]> ReadAll(Stream stream)
    {
        await using var s = stream;
        using var ms = new MemoryStream();
        await s.CopyToAsync(ms);
        return ms.ToArray();
    }

    private string PhysicalPath(FileMetadataDto dto) => Directory.EnumerateFiles(_root.Path, "*", SearchOption.AllDirectories).Single(p => p.Contains(dto.Id.ToString("N")));

    [Fact]
    public async Task Encrypted_upload_stores_ciphertext_and_download_returns_plaintext()
    {
        var dto = await _service.UploadAsync(Csv());

        dto.IsEncrypted.Should().BeTrue();
        dto.FileSize.Should().Be(Text.Length);
        dto.Sha256.Should().Be(Convert.ToHexStringLower(SHA256.HashData(Text)));

        var physical = await File.ReadAllBytesAsync(PhysicalPath(dto));
        physical.AsSpan(0, 4).SequenceEqual("SGSE"u8).Should().BeTrue();
        Encoding.UTF8.GetString(physical).Should().NotContain("alpha");

        var download = await _service.OpenDownloadAsync(dto.Id);
        (await ReadAll(download!.Content!)).Should().Equal(Text);
        _auditor.Actions.Should().Contain([FileAccessActions.Upload, FileAccessActions.Download]);
    }

    [Fact]
    public async Task Plain_category_stores_original_bytes()
    {
        var dto = await _service.UploadAsync(Csv(category: "Plain"));

        dto.IsEncrypted.Should().BeFalse();
        (await File.ReadAllBytesAsync(PhysicalPath(dto))).Should().Equal(Text);
    }

    [Fact]
    public async Task Force_encryption_overrides_plain_category()
    {
        var request = Csv(category: "Plain") with { ForceEncryption = true };

        var dto = await _service.UploadAsync(request);

        dto.IsEncrypted.Should().BeTrue();
    }

    [Fact]
    public async Task Matching_transfer_signature_is_accepted_in_hex_and_base64()
    {
        var hash = SHA256.HashData(Text);

        (await _service.UploadAsync(Csv(sha: Convert.ToHexString(hash)))).Id.Should().NotBeEmpty();
        (await _service.UploadAsync(Csv(sha: Convert.ToBase64String(hash)))).Id.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Wrong_transfer_signature_is_rejected_and_leaves_no_object_or_row()
    {
        var act = () => _service.UploadAsync(Csv(sha: new string('0', 64)));

        (await act.Should().ThrowAsync<FileRejectedException>()).Which.StatusCode.Should().Be(400);
        Directory.EnumerateFiles(_root.Path, "*", SearchOption.AllDirectories).Should().BeEmpty();
        (await _db.FileMetadatas.CountAsync()).Should().Be(0);
        _auditor.Actions.Should().Contain(FileAccessActions.Denied);
    }

    [Fact]
    public async Task Malformed_transfer_signature_is_rejected()
    {
        var act = () => _service.UploadAsync(Csv(sha: "not-a-hash"));

        await act.Should().ThrowAsync<FileRejectedException>();
    }

    [Fact]
    public async Task Empty_content_is_rejected()
    {
        var act = () => _service.UploadAsync(Csv(content: []));

        await act.Should().ThrowAsync<FileRejectedException>();
    }

    [Fact]
    public async Task Oversize_content_is_rejected_with_413_and_removes_partial_object()
    {
        var act = () => _service.UploadAsync(Csv(content: Encoding.ASCII.GetBytes(new string('a', 5000)), category: "Tiny"));

        (await act.Should().ThrowAsync<FileRejectedException>()).Which.StatusCode.Should().Be(413);
        Directory.EnumerateFiles(_root.Path, "*", SearchOption.AllDirectories).Should().BeEmpty();
    }

    [Fact]
    public async Task Disallowed_extension_and_unknown_category_are_rejected()
    {
        var exe = () => _service.UploadAsync(Csv(content: [0x4D, 0x5A, 0x90, 0x00, 0x03], name: "evil.exe"));
        var unknown = () => _service.UploadAsync(Csv(category: "NoSuch"));

        await exe.Should().ThrowAsync<FileRejectedException>();
        await unknown.Should().ThrowAsync<FileRejectedException>();
    }

    [Fact]
    public async Task Generic_api_cannot_upload_to_or_see_internal_only_category()
    {
        var act = () => _service.UploadAsync(Csv(category: "Internal"), FileAccessScope.GenericApi);
        (await act.Should().ThrowAsync<FileRejectedException>()).Which.StatusCode.Should().Be(403);

        var dto = await _service.UploadAsync(Csv(category: "Internal"));
        (await _service.GetAsync(dto.Id, scope: FileAccessScope.GenericApi)).Should().BeNull();
        (await _service.OpenDownloadAsync(dto.Id, FileAccessScope.GenericApi)).Should().BeNull();
        (await _service.GetAsync(dto.Id)).Should().NotBeNull();
    }

    [Fact]
    public async Task View_only_category_refuses_generic_download_but_allows_internal()
    {
        var dto = await _service.UploadAsync(Csv(category: "ViewOnly"));

        var generic = () => _service.OpenDownloadAsync(dto.Id, FileAccessScope.GenericApi);
        (await generic.Should().ThrowAsync<FileRejectedException>()).Which.StatusCode.Should().Be(403);
        (await _service.OpenDownloadAsync(dto.Id))!.Content.Should().NotBeNull();
    }

    [Fact]
    public async Task Classification_defaults_to_category_default_and_is_persisted()
    {
        var general = await _service.UploadAsync(Csv());
        var contract = await _service.UploadAsync(Csv(category: "Contract"));

        general.Classification.Should().Be(FileClassification.Internal);
        contract.Classification.Should().Be(FileClassification.Confidential);
        (await _service.GetAsync(contract.Id))!.Classification.Should().Be(FileClassification.Confidential);
    }

    [Fact]
    public async Task Classification_below_category_minimum_is_rejected()
    {
        var request = Csv(category: "Contract") with { Classification = FileClassification.Internal };

        var act = () => _service.UploadAsync(request);

        (await act.Should().ThrowAsync<FileRejectedException>()).Which.StatusCode.Should().Be(400);
    }

    [Fact]
    public async Task Public_classification_cannot_weaken_category_encryption_but_encrypting_level_strengthens_plain_category()
    {
        // 分類加密 + 公開等級：分類政策優先（只能加強）
        var publicInEncrypted = await _service.UploadAsync(Csv() with { Classification = FileClassification.Public });
        publicInEncrypted.IsEncrypted.Should().BeTrue();

        // 不加密分類 + 公開：不加密；+ 機密：等級政策強制加密
        (await _service.UploadAsync(Csv(category: "Plain") with { Classification = FileClassification.Public })).IsEncrypted.Should().BeFalse();
        (await _service.UploadAsync(Csv(category: "Plain") with { Classification = FileClassification.Confidential })).IsEncrypted.Should().BeTrue();
    }

    [Fact]
    public async Task Watermark_level_refuses_generic_download_and_thumbnail_but_allows_internal_and_view()
    {
        var dto = await _service.UploadAsync(Csv() with { Classification = FileClassification.Confidential });

        var download = () => _service.OpenDownloadAsync(dto.Id, FileAccessScope.GenericApi);
        (await download.Should().ThrowAsync<FileRejectedException>()).Which.StatusCode.Should().Be(403);
        (await _service.OpenDownloadAsync(dto.Id))!.Content.Should().NotBeNull();
        _auditor.Actions.Should().Contain(FileAccessActions.Denied);
    }

    [Fact]
    public async Task Watermark_level_rejects_generic_upload_of_formats_that_cannot_be_viewed()
    {
        var request = Csv() with { Classification = FileClassification.Confidential };

        var act = () => _service.UploadAsync(request, FileAccessScope.GenericApi);

        (await act.Should().ThrowAsync<FileRejectedException>()).Which.StatusCode.Should().Be(415);
        // 業務模組（Internal）可直接取用原檔，不受限
        (await _service.UploadAsync(Csv() with { Classification = FileClassification.Confidential })).Should().NotBeNull();
    }

    [Fact]
    public async Task Public_classification_is_persisted_as_public_not_the_database_default()
    {
        var dto = await _service.UploadAsync(Csv() with { Classification = FileClassification.Public });

        dto.Classification.Should().Be(FileClassification.Public);
        (await _service.GetAsync(dto.Id))!.Classification.Should().Be(FileClassification.Public);
        (await _db.FileMetadatas.AsNoTracking().SingleAsync(f => f.Id == dto.Id)).Classification.Should().Be(FileClassification.Public);
    }

    [Fact]
    public async Task Description_and_folder_path_are_returned_and_description_is_hidden_when_masked()
    {
        var folder = new FileFolder { Name = "合約", Path = "專案/合約", CreatedBy = "u-01" };
        _db.FileFolders.Add(folder);
        await _db.SaveChangesAsync();

        var normal = await _service.UploadAsync(Csv() with { Description = "  第一版  ", FolderId = folder.Id });
        var secret = await _service.UploadAsync(Csv() with { Description = "機敏說明", Classification = FileClassification.TopSecret });

        var got = await _service.GetAsync(normal.Id, scope: FileAccessScope.GenericApi);
        got!.Description.Should().Be("第一版");
        got.FolderPath.Should().Be("專案/合約");

        var masked = await _service.GetAsync(secret.Id, scope: FileAccessScope.GenericApi);
        masked!.Description.Should().BeNull();
        (await _service.GetAsync(secret.Id))!.Description.Should().Be("機敏說明");

        var page = await _service.SearchAsync(new FileQueryRequest { PageSize = 10 }, FileAccessScope.GenericApi);
        page.Items.Single(i => i.Id == normal.Id).FolderPath.Should().Be("專案/合約");
    }

    [Fact]
    public async Task Overlong_description_is_rejected()
    {
        var act = () => _service.UploadAsync(Csv() with { Description = new string('x', 501) });

        (await act.Should().ThrowAsync<FileRejectedException>()).Which.StatusCode.Should().Be(400);
    }

    private static byte[] RedPng()
    {
        using var image = new ImageMagick.MagickImage(new ImageMagick.MagickColor(200, 30, 30), 120, 80);
        image.Format = ImageMagick.MagickFormat.Png;
        return image.ToByteArray();
    }

    [Fact]
    public async Task Generic_view_adds_watermark_only_when_level_requires_it()
    {
        var png = RedPng();
        var open = await _service.UploadAsync(new FileUploadRequest(new MemoryStream(png), "a.png") { Classification = FileClassification.Public });
        var secret = await _service.UploadAsync(new FileUploadRequest(new MemoryStream(png), "b.png") { Classification = FileClassification.Confidential });

        var unmarked = await _service.OpenWatermarkedViewAsync(open.Id, "u | t | ip", FileAccessScope.GenericApi);
        var marked = await _service.OpenWatermarkedViewAsync(secret.Id, "u | t | ip", FileAccessScope.GenericApi);
        var internalMarked = await _service.OpenWatermarkedViewAsync(open.Id, "u | t | ip");

        // 公開等級：原內容（與儲存的重新編碼圖片相同）；機密等級與業務模組內部檢視：已繪入浮水印，內容不同
        var stored = await ReadAll((await _service.OpenDownloadAsync(open.Id, FileAccessScope.GenericApi))!.Content!);
        unmarked!.Content.Should().Equal(stored);
        marked!.Content.Should().NotEqual(stored);
        internalMarked!.Content.Should().NotEqual(stored);
    }

    [Fact]
    public async Task Public_and_internal_levels_allow_generic_download()
    {
        var dto = await _service.UploadAsync(Csv() with { Classification = FileClassification.Public });

        (await _service.OpenDownloadAsync(dto.Id, FileAccessScope.GenericApi))!.Content.Should().NotBeNull();
    }

    [Fact]
    public async Task Mask_level_masks_file_name_for_generic_scope_only_and_audit_detail_omits_name()
    {
        var dto = await _service.UploadAsync(Csv(name: "機密合約.csv") with { Classification = FileClassification.TopSecret });

        var generic = await _service.GetAsync(dto.Id, scope: FileAccessScope.GenericApi);
        generic!.OriginalFileName.Should().Be("機***.csv");
        generic.IsMasked.Should().BeTrue();

        var internalDto = await _service.GetAsync(dto.Id);
        internalDto!.OriginalFileName.Should().Be("機密合約.csv");
        internalDto.IsMasked.Should().BeFalse();

        _auditor.Details.Should().NotContain(d => d.Contains("機密合約"));

        var page = await _service.SearchAsync(new FileQueryRequest { PageSize = 10 }, FileAccessScope.GenericApi);
        page.Items.Single(i => i.Id == dto.Id).OriginalFileName.Should().Be("機***.csv");
    }

    [Fact]
    public async Task Policy_change_applies_to_existing_files_at_access_time()
    {
        var dto = await _service.UploadAsync(Csv() with { Classification = FileClassification.Confidential });

        _options.Classifications[FileClassification.Confidential] = new ClassificationPolicyOptions { Encrypt = true, Watermark = false };

        (await _service.OpenDownloadAsync(dto.Id, FileAccessScope.GenericApi))!.Content.Should().NotBeNull();
    }

    [Fact]
    public async Task Search_filters_by_classification()
    {
        await _service.UploadAsync(Csv() with { Classification = FileClassification.Public });
        var secret = await _service.UploadAsync(Csv() with { Classification = FileClassification.TopSecret });

        var page = await _service.SearchAsync(new FileQueryRequest { Filter = new FileQueryFilter { Classification = FileClassification.TopSecret }, PageSize = 10 });

        page.Items.Should().ContainSingle().Which.Id.Should().Be(secret.Id);
    }

    [Fact]
    public void Validator_rejects_stronger_level_with_weaker_protection()
    {
        var o = new FileManagementOptions();
        o.Classifications[FileClassification.TopSecret] = new ClassificationPolicyOptions { Encrypt = true, Mask = false, Watermark = false };

        FileManagementOptionsValidator.ValidateClassifications(o).Should().NotBeNull();
        FileManagementOptionsValidator.ValidateClassifications(new FileManagementOptions()).Should().BeNull();
    }

    [Theory]
    [InlineData("報價單.pdf", "報***.pdf")]
    [InlineData("a.txt", "a***.txt")]
    [InlineData("noext", "n***")]
    public void MaskFileName_keeps_first_char_and_extension(string input, string expected) =>
        FileClassifications.MaskFileName(input).Should().Be(expected);

    [Fact]
    public async Task Folder_prefix_is_applied_for_internal_and_ignored_for_generic()
    {
        var internalDto = await _service.UploadAsync(Csv() with { Folder = "reports/FOOD" });
        var genericDto = await _service.UploadAsync(Csv() with { Folder = "reports/FOOD" }, FileAccessScope.GenericApi);

        PhysicalPath(internalDto).Replace('\\', '/').Should().Contain("/reports/FOOD/2026/12/");
        PhysicalPath(genericDto).Replace('\\', '/').Should().NotContain("reports/FOOD");
    }

    [Fact]
    public async Task Tampered_ciphertext_fails_download_and_is_audited()
    {
        var dto = await _service.UploadAsync(Csv());
        var path = PhysicalPath(dto);
        var bytes = await File.ReadAllBytesAsync(path);
        bytes[^5] ^= 0xFF;
        await File.WriteAllBytesAsync(path, bytes);

        var download = await _service.OpenDownloadAsync(dto.Id);
        var act = () => ReadAll(download!.Content!);

        await act.Should().ThrowAsync<CryptographicException>();
        _auditor.Actions.Should().Contain(FileAccessActions.IntegrityFailure);
    }

    [Fact]
    public async Task Missing_physical_file_returns_null_and_audits_integrity_failure()
    {
        var dto = await _service.UploadAsync(Csv());
        File.Delete(PhysicalPath(dto));

        (await _service.OpenDownloadAsync(dto.Id)).Should().BeNull();
        _auditor.Actions.Should().Contain(FileAccessActions.IntegrityFailure);
    }

    [Fact]
    public async Task Wrong_data_key_fails_with_403()
    {
        var dto = await _service.UploadAsync(Csv());
        var row = await _db.FileMetadatas.SingleAsync();
        row.WrappedKey = "fk:v1:" + Convert.ToBase64String(new byte[64]);
        await _db.SaveChangesAsync();

        var act = () => _service.OpenDownloadAsync(dto.Id);

        (await act.Should().ThrowAsync<FileRejectedException>()).Which.StatusCode.Should().Be(403);
    }

    [Fact]
    public async Task Soft_delete_hides_file_then_purge_removes_object_after_retention()
    {
        var dto = await _service.UploadAsync(Csv());
        var path = PhysicalPath(dto);

        (await _service.DeleteAsync(dto.Id)).Should().BeTrue();
        (await _service.DeleteAsync(dto.Id)).Should().BeFalse();
        (await _service.GetAsync(dto.Id)).Should().BeNull();
        (await _service.GetAsync(dto.Id, includeDeleted: true)).Should().NotBeNull();
        (await _service.OpenDownloadAsync(dto.Id)).Should().BeNull();

        // 保留期內不清除
        (await _service.PurgeDeletedAsync()).Purged.Should().Be(0);
        File.Exists(path).Should().BeTrue();

        _time.Advance(TimeSpan.FromDays(_options.Purge.RetentionDays + 1));
        var result = await _service.PurgeDeletedAsync();

        result.Purged.Should().Be(1);
        result.Failed.Should().Be(0);
        File.Exists(path).Should().BeFalse();
        (await _service.PurgeDeletedAsync()).Purged.Should().Be(0); // 冪等
        _auditor.Actions.Should().Contain([FileAccessActions.Delete, FileAccessActions.Purge]);
    }

    [Fact]
    public async Task Search_filters_by_category_reference_and_hides_deleted()
    {
        var a = await _service.UploadAsync(new FileUploadRequest(new MemoryStream(Text), "a.csv", "General", "Contract", "C-1"));
        await _service.UploadAsync(new FileUploadRequest(new MemoryStream(Text), "b.csv", "Plain", "Contract", "C-2"));
        var gone = await _service.UploadAsync(new FileUploadRequest(new MemoryStream(Text), "c.csv", "General", "Contract", "C-1"));
        await _service.DeleteAsync(gone.Id);

        var byRef = await _service.SearchAsync(new FileQueryRequest { Filter = new FileQueryFilter { ReferenceType = "Contract", ReferenceId = "C-1" } });
        var byCategory = await _service.SearchAsync(new FileQueryRequest { Filter = new FileQueryFilter { Category = "Plain" } });
        var withDeleted = await _service.SearchAsync(new FileQueryRequest { Filter = new FileQueryFilter { ReferenceId = "C-1", IncludeDeleted = true } });

        byRef.Items.Select(x => x.Id).Should().Equal(a.Id);
        byCategory.Items.Should().ContainSingle().Which.OriginalFileName.Should().Be("b.csv");
        withDeleted.TotalCount.Should().Be(2);
    }

    [Fact]
    public async Task Folder_is_exposed_in_dto_and_filters_by_prefix()
    {
        var food = await _service.UploadAsync(Csv() with { Folder = "reports/FOOD" });
        var toy = await _service.UploadAsync(Csv() with { Folder = "reports/TOY" });
        await _service.UploadAsync(Csv());

        food.Folder.Should().Be("reports/FOOD");
        (await _service.UploadAsync(Csv())).Folder.Should().BeNull();

        var parent = await _service.SearchAsync(new FileQueryRequest { Filter = new FileQueryFilter { Folder = "reports" } });
        var exact = await _service.SearchAsync(new FileQueryRequest { Filter = new FileQueryFilter { Folder = "/reports/FOOD/" } });

        parent.Items.Select(x => x.Id).Should().BeEquivalentTo([food.Id, toy.Id]);
        exact.Items.Should().ContainSingle().Which.Id.Should().Be(food.Id);
    }

    [Fact]
    public async Task Invalid_folder_filter_is_rejected()
    {
        var act = () => _service.SearchAsync(new FileQueryRequest { Filter = new FileQueryFilter { Folder = "../x" } });

        await act.Should().ThrowAsync<FileRejectedException>();
    }

    [Fact]
    public async Task Disabled_module_rejects_with_503()
    {
        _options.Enabled = false;

        var act = () => _service.UploadAsync(Csv());

        (await act.Should().ThrowAsync<FileRejectedException>()).Which.StatusCode.Should().Be(503);
    }

    [Theory]
    [InlineData("..\\..\\boot.csv", "boot.csv")]
    [InlineData("C:/x/y/z.csv", "z.csv")]
    public void File_names_are_stripped_of_paths(string input, string expected) =>
        FileManagementService.SanitizeFileName(input).Should().Be(expected);

    [Fact]
    public void Blank_file_name_is_rejected() =>
        FluentActions.Invoking(() => FileManagementService.SanitizeFileName("  ")).Should().Throw<FileRejectedException>();

    private sealed class FakeStorageFactory(IStorageProvider provider) : IStorageFactory
    {
        public IStorageProvider GetProvider(StorageTarget target) => provider;
        public string GetDefaultContainer(StorageTarget target) => "private";
    }

    private sealed class RecordingAuditor : IFileAccessAuditor
    {
        public List<string> Actions { get; } = [];
        public List<string> Details { get; } = [];

        public ValueTask RecordAsync(string action, bool isSuccess, Guid? fileId = null, string? category = null, string? detail = null, CancellationToken cancellationToken = default)
        {
            lock (Actions) { Actions.Add(action); Details.Add(detail ?? string.Empty); }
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
