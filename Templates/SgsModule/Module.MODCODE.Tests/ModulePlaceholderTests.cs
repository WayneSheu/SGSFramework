using FluentAssertions;
using Microsoft.AspNetCore.Http;
using SGS.Modules.MODCODE.Application.Auditing;
using SGS.Modules.MODCODE.Application.Features.Samples.Commands;
using SGS.Modules.MODCODE.Application.Features.Samples.Dtos;
using SGS.Modules.MODCODE.Infrastructure.Entities;
using SGSFramework.Core.Abstractions.Logings;
using SGSFramework.Core.Errors;
using SGSFramework.Core.FileManagement;
using System.ComponentModel.DataAnnotations;
using Xunit;

namespace SGS.Modules.MODCODE.Tests;

public class SampleEntityTests
{
    [Fact]
    public void Create_NormalizesCode_AndDefaultsToActive()
    {
        var entity = SampleEntity.Create("  ab-01 ", " 名稱 ", "  ");

        entity.Code.Should().Be("AB-01");
        entity.Name.Should().Be("名稱");
        entity.Description.Should().BeNull();
        entity.IsActive.Should().BeTrue();
        entity.IsDeleted.Should().BeFalse();
    }

    [Theory]
    [InlineData("", "name")]
    [InlineData("code", " ")]
    public void Create_RequiresCodeAndName(string code, string name)
    {
        var act = () => SampleEntity.Create(code, name, null);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void UpdateDetails_ChangesFields_ButNotCode()
    {
        var entity = SampleEntity.Create("A1", "舊名稱", null);

        entity.UpdateDetails("新名稱", "說明", isActive: false);

        entity.Code.Should().Be("A1");
        entity.Name.Should().Be("新名稱");
        entity.Description.Should().Be("說明");
        entity.IsActive.Should().BeFalse();
    }

    [Fact]
    public void MarkDeleted_SetsSoftDeleteFields_AndBlocksFurtherUpdates()
    {
        var entity = SampleEntity.Create("A1", "名稱", null);
        var now = new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);

        entity.MarkDeleted("tester", now);

        entity.IsDeleted.Should().BeTrue();
        entity.DeletedBy.Should().Be("tester");
        entity.DeletedOnUtc.Should().Be(now);
        var act = () => entity.UpdateDetails("x", null, true);
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void MarkDeleted_IsIdempotent()
    {
        var entity = SampleEntity.Create("A1", "名稱", null);
        var first = new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);

        entity.MarkDeleted("first", first);
        entity.MarkDeleted("second", first.AddDays(1));

        entity.DeletedBy.Should().Be("first");
        entity.DeletedOnUtc.Should().Be(first);
    }
}

public class SampleValidationTests
{
    private static IList<ValidationResult> Validate(object model)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(model, new ValidationContext(model), results, validateAllProperties: true);
        return results;
    }

    [Fact]
    public void CreateCommand_Valid_PassesValidation()
    {
        Validate(new CreateSampleCommand { Code = "A1", Name = "名稱" }).Should().BeEmpty();
    }

    [Fact]
    public void CreateCommand_MissingCodeAndName_Fails()
    {
        Validate(new CreateSampleCommand()).Should().HaveCount(2);
    }

    [Fact]
    public void CreateCommand_TooLongCode_Fails()
    {
        Validate(new CreateSampleCommand { Code = new string('A', 21), Name = "名稱" })
            .Should().ContainSingle();
    }

    [Theory]
    [InlineData(0, 20)]
    [InlineData(1, 0)]
    [InlineData(1, 201)]
    public void SearchRequest_OutOfRangePaging_Fails(int pageIndex, int pageSize)
    {
        Validate(new SampleSearchRequest { PageIndex = pageIndex, PageSize = pageSize }).Should().NotBeEmpty();
    }

    [Fact]
    public void SearchRequest_Defaults_AreValid()
    {
        Validate(new SampleSearchRequest()).Should().BeEmpty();
    }
}

public class SampleAttachmentTests
{
    [Fact]
    public void Create_TrimsFileName_AndAssignsNewId()
    {
        var fileId = Guid.NewGuid();

        var entity = SampleAttachmentEntity.Create(1, fileId, "  報告.pdf ", "application/pdf", 1024, new string('a', 64));

        entity.Id.Should().NotBe(Guid.Empty);
        entity.SampleId.Should().Be(1);
        entity.FileId.Should().Be(fileId);
        entity.OriginalFileName.Should().Be("報告.pdf");
        entity.IsDeleted.Should().BeFalse();
    }

    [Fact]
    public void Create_RequiresSampleAndFile()
    {
        var noSample = () => SampleAttachmentEntity.Create(0, Guid.NewGuid(), "a.pdf", "application/pdf", 1, "x");
        var noFile = () => SampleAttachmentEntity.Create(1, Guid.Empty, "a.pdf", "application/pdf", 1, "x");
        var noName = () => SampleAttachmentEntity.Create(1, Guid.NewGuid(), " ", "application/pdf", 1, "x");

        noSample.Should().Throw<ArgumentOutOfRangeException>();
        noFile.Should().Throw<ArgumentException>();
        noName.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Attachment_MarkDeleted_SetsFields_AndIsIdempotent()
    {
        var entity = SampleAttachmentEntity.Create(1, Guid.NewGuid(), "a.pdf", "application/pdf", 1, new string('a', 64));
        var first = new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero);

        entity.MarkDeleted("first", first);
        entity.MarkDeleted("second", first.AddDays(1));

        entity.IsDeleted.Should().BeTrue();
        entity.DeletedBy.Should().Be("first");
        entity.DeletedOnUtc.Should().Be(first);
    }

    [Theory]
    [InlineData(0, 20)]
    [InlineData(1, 0)]
    [InlineData(1, 201)]
    public void AttachmentSearchRequest_OutOfRangePaging_Fails(int pageIndex, int pageSize)
    {
        var model = new SampleAttachmentSearchRequest { PageIndex = pageIndex, PageSize = pageSize };
        var results = new List<ValidationResult>();

        Validator.TryValidateObject(model, new ValidationContext(model), results, validateAllProperties: true)
            .Should().BeFalse();
    }

    [Theory]
    [InlineData(503, ErrorType.DependencyFailure)]
    [InlineData(403, ErrorType.Forbidden)]
    [InlineData(413, ErrorType.Validation)]
    [InlineData(415, ErrorType.Validation)]
    [InlineData(400, ErrorType.Validation)]
    public void MapRejected_MapsFmsStatusToErrorType(int statusCode, ErrorType expected)
    {
        var error = UploadSampleAttachmentCommandHandler.MapRejected(new FileRejectedException("rejected", statusCode));

        error.Type.Should().Be(expected);
    }
}

public class SampleOperationAuditorTests
{
    private sealed class FakeSecurityLogger : ISecurityLogger
    {
        public List<(string EventCode, string Category, string? UserId, string ClientIp)> Calls { get; } = [];
        public bool ThrowOnLog { get; init; }

        public void LogSecurity(string eventCode, string eventCategory, string? userId, string clientIp, string messageTemplate, params object?[] propertyValues)
        {
            if (ThrowOnLog) throw new InvalidOperationException("log failure");
            Calls.Add((eventCode, eventCategory, userId, clientIp));
        }
    }

    [Fact]
    public void Record_Success_UsesActionAsEventCode_AndFallbackIpWithoutHttpContext()
    {
        var logger = new FakeSecurityLogger();
        var auditor = new SampleOperationAuditor(new HttpContextAccessor(), logger);

        auditor.Record(SampleAuditActions.AttachmentDownload, true, 1, Guid.NewGuid(), "a.pdf");

        logger.Calls.Should().ContainSingle();
        logger.Calls[0].EventCode.Should().Be(SampleAuditActions.AttachmentDownload);
        logger.Calls[0].Category.Should().Be(SampleAuditActions.Category);
        logger.Calls[0].ClientIp.Should().Be("unknown");
    }

    [Fact]
    public void Record_Failure_AppendsFailedSuffix()
    {
        var logger = new FakeSecurityLogger();
        var auditor = new SampleOperationAuditor(new HttpContextAccessor(), logger);

        auditor.Record(SampleAuditActions.SampleDelete, false, 1, null, "NOT_FOUND");

        logger.Calls.Should().ContainSingle().Which.EventCode.Should().EndWith("-FAILED");
    }

    [Fact]
    public void Record_WithoutLogger_OrWhenLoggerThrows_DoesNotThrow()
    {
        var noLogger = new SampleOperationAuditor(new HttpContextAccessor());
        var throwing = new SampleOperationAuditor(new HttpContextAccessor(), new FakeSecurityLogger { ThrowOnLog = true });

        var act = () =>
        {
            noLogger.Record(SampleAuditActions.AttachmentUpload, true, 1);
            throwing.Record(SampleAuditActions.AttachmentUpload, true, 1);
        };

        act.Should().NotThrow();
    }

    [Theory]
    [InlineData(0, 20)]
    [InlineData(1, 0)]
    [InlineData(1, 201)]
    public void HistorySearchRequest_OutOfRangePaging_Fails(int pageIndex, int pageSize)
    {
        var model = new SampleHistorySearchRequest { PageIndex = pageIndex, PageSize = pageSize };
        var results = new List<ValidationResult>();

        Validator.TryValidateObject(model, new ValidationContext(model), results, validateAllProperties: true)
            .Should().BeFalse();
    }
}
