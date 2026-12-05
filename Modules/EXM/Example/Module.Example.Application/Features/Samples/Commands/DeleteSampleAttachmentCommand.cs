using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SGS.Modules.Example.Infrastructure.Dbcontexts;
using SGSFramework.Core.Errors;
using SGSFramework.Core.FileManagement;
using SGSFramework.Core.Results;

namespace SGS.Modules.Example.Application.Features.Samples.Commands;

/// <summary>刪除範例附件指令（軟刪除業務關聯，並通知 FMS 虛擬刪除檔案）</summary>
/// <param name="SampleId">所屬範例識別碼（取自路由）</param>
/// <param name="AttachmentId">附件識別碼</param>
/// <param name="DeletedBy">刪除者（由 Controller 以目前使用者帶入）</param>
public sealed record DeleteSampleAttachmentCommand(int SampleId, Guid AttachmentId, string DeletedBy) : IRequest<Result<bool>>;

/// <summary>
/// 刪除範例附件指令處理器。
/// 順序：先標記業務紀錄已刪除並存檔，再請 FMS 刪除檔案。
/// 若 FMS 刪除失敗只記錄錯誤、不讓使用者操作失敗：業務上附件已不可見，殘留實體檔案由維運依日誌清理（FMS 本身亦有保留期清除機制）。
/// 與上傳相反的順序是刻意的：避免「檔案已刪、紀錄仍在」造成下載時才發現檔案遺失。
/// </summary>
public sealed class DeleteSampleAttachmentCommandHandler(
    ExampleDbContext db,
    IFileManagementService files,
    ILogger<DeleteSampleAttachmentCommandHandler> logger,
    TimeProvider? timeProvider = null)
    : IRequestHandler<DeleteSampleAttachmentCommand, Result<bool>>
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<Result<bool>> Handle(DeleteSampleAttachmentCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // 同時比對 SampleId 與 AttachmentId，避免以他人資料的附件識別碼越權刪除
        var attachment = await db.SampleAttachments
            .FirstOrDefaultAsync(x => x.Id == request.AttachmentId && x.SampleId == request.SampleId, cancellationToken)
            .ConfigureAwait(false);
        if (attachment is null)
        {
            return Error.NotFound("Example_ATTACHMENT_NOT_FOUND", "附件不存在。");
        }

        // 模組資料庫僅掛載稽核攔截器，須明確標記軟刪除，不可依賴 Remove()
        attachment.MarkDeleted(string.IsNullOrWhiteSpace(request.DeletedBy) ? "System" : request.DeletedBy, _timeProvider.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await files.DeleteAsync(attachment.FileId, FileAccessScope.Internal, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "[Example] 附件 {AttachmentId} 已標記刪除，但 FMS 刪除檔案 {FileId} 失敗，請維運清理。", attachment.Id, attachment.FileId);
        }

        return true;
    }
}
