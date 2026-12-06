using MediatR;
using Microsoft.EntityFrameworkCore;
using SGS.Modules.MODCODE.Application.Features.Samples.Dtos;
using SGS.Modules.MODCODE.Infrastructure.Dbcontexts;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Logging;
using SGSFramework.Core.Paginations;
using SGSFramework.Core.Results;

namespace SGS.Modules.MODCODE.Application.Features.Samples.Queries
{
    /// <summary>分頁查詢範例變更歷程（範例本身 + 其附件，新到舊）</summary>
    public sealed record SearchSampleHistoryQuery(int SampleId, SampleHistorySearchRequest Request)
        : IRequest<Result<PagedResult<SampleHistoryDto>>>;

    /// <summary>
    /// 資料日誌存放於獨立日誌庫，模組只透過 Core 契約 <see cref="ILogReadSource"/> 唯讀查詢，不直接依賴日誌模組。
    /// 以「資料表綱要 + 資料表名稱 + 主鍵值」精準比對，避免用 LIKE 造成誤中（例如 Id 5 與 Id 51）。
    /// 主鍵值於資料日誌為 JSON：整數 {"Id":5}、Guid {"Id":"xxxxxxxx-..."}。
    /// </summary>
    public sealed class SearchSampleHistoryQueryHandler(MODCODEDbContext db, ILogReadSource? logSource = null)
        : IRequestHandler<SearchSampleHistoryQuery, Result<PagedResult<SampleHistoryDto>>>
    {
        private const string Schema = "modlower";
        private const string SampleTable = "Samples";
        private const string AttachmentTable = "SampleAttachments";

        public async Task<Result<PagedResult<SampleHistoryDto>>> Handle(SearchSampleHistoryQuery request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            var req = request.Request ?? new SampleHistorySearchRequest();

            if (logSource is null)
            {
                return Error.DependencyFailure("MODCODE_AUDIT_LOG_UNAVAILABLE", "日誌模組未啟用，無法查詢變更歷程。");
            }

            // 範例已軟刪除仍可查歷程（稽核需求），所以只確認「曾經存在」
            var sampleExists = await db.Samples.AsNoTracking().AnyAsync(x => x.Id == request.SampleId, cancellationToken).ConfigureAwait(false);
            if (!sampleExists)
            {
                return Error.NotFound("MODCODE_SAMPLE_NOT_FOUND", $"找不到 ID 為 {request.SampleId} 的資料。");
            }

            var pageIndex = Math.Max(1, req.PageIndex);
            var pageSize = Math.Clamp(req.PageSize, 1, 200);

            var sampleKey = $"{{\"Id\":{request.SampleId}}}";
            var attachmentKeys = (await db.SampleAttachments.AsNoTracking()
                    .Where(x => x.SampleId == request.SampleId)
                    .Select(x => x.Id)
                    .ToListAsync(cancellationToken).ConfigureAwait(false))
                .Select(id => $"{{\"Id\":\"{id:D}\"}}")
                .ToList();

            var query = logSource.AuditLogs.AsNoTracking()
                .Where(x => x.Schema == Schema
                    && ((x.TableName == SampleTable && x.KeyValues == sampleKey)
                        || (x.TableName == AttachmentTable && x.KeyValues != null && attachmentKeys.Contains(x.KeyValues))));

            var total = await query.CountAsync(cancellationToken).ConfigureAwait(false);

            var rows = await query
                .OrderByDescending(x => x.Timestamp).ThenByDescending(x => x.Id)
                .Skip((pageIndex - 1) * pageSize).Take(pageSize)
                .Select(x => new SampleHistoryDto
                {
                    Id = x.Id,
                    Timestamp = x.Timestamp,
                    Target = x.TableName == AttachmentTable ? "Attachment" : "Sample",
                    Action = x.Action,
                    ChangedColumns = x.ChangedColumns,
                    OldValues = x.OldValues,
                    NewValues = x.NewValues,
                    UserId = x.UserId,
                    UserName = x.UserName,
                    RemoteIp = x.RemoteIp,
                    TraceId = x.TraceId
                })
                .ToListAsync(cancellationToken).ConfigureAwait(false);

            return Result.Success(new PagedResult<SampleHistoryDto>(rows, total, pageIndex, pageSize));
        }
    }
}
