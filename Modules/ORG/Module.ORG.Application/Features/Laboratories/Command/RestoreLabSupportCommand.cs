using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SGS.Modules.ORG.Infrastructure.Dbcontexts;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Results;

namespace SGS.Modules.ORG.Application.Features.Laboratories.Command
{
    /// <summary>
    /// 恢復（重新啟用）已撤銷的實驗室支援，沿用原本的支援期間。
    /// 支援期間已結束者不可直接恢復，須先以編輯重新設定期間（編輯儲存本身即會重新啟用）。
    /// </summary>
    public sealed record RestoreLabSupportCommand(Guid UserId, int LabId, string? OperatorId = null)
        : IRequest<Result<bool>>;

    public sealed class RestoreLabSupportCommandHandler : IRequestHandler<RestoreLabSupportCommand, Result<bool>>
    {
        private readonly DbContext _context;
        private readonly ORGDbContext _orgContext;
        private readonly TimeProvider _clock;
        private readonly ILogger<RestoreLabSupportCommandHandler> _logger;

        public RestoreLabSupportCommandHandler(
            DbContext context, ORGDbContext orgContext, TimeProvider clock, ILogger<RestoreLabSupportCommandHandler> logger)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            _orgContext = orgContext ?? throw new ArgumentNullException(nameof(orgContext));
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public async Task<Result<bool>> Handle(RestoreLabSupportCommand request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);

            if (request.UserId == Guid.Empty || request.LabId <= 0)
            {
                return Result.Failure<bool>(
                    Error.Validation("LABSUPPORT_INVALID_PARAMS", "參數無效：UserId 與 LabId 必須為合法數值。"));
            }

            var mapping = await _context.Set<UserLabMapping>()
                .FirstOrDefaultAsync(x => x.UserId == request.UserId && x.LabId == request.LabId, cancellationToken);

            if (mapping is null)
            {
                return Result.Failure<bool>(
                    Error.NotFound("LABSUPPORT_NOT_FOUND", "找不到該人員與實驗室的支援紀錄。"));
            }

            if (mapping.AssignmentType != LabAssignmentType.Support)
            {
                return Result.Failure<bool>(
                    Error.Validation("LABSUPPORT_NOT_SUPPORT_TYPE", "僅能恢復歸屬類別為「支援」的紀錄。"));
            }

            if (mapping.IsActive)
            {
                return Result.Success(true); // 已是啟用狀態：冪等
            }

            // 期間已結束：恢復後會立刻是「已到期」，沒有意義；請使用者先重新設定期間
            var now = _clock.GetUtcNow();
            if (!mapping.ExpiryDate.HasValue || mapping.ExpiryDate.Value < now)
            {
                var ended = mapping.ExpiryDate?.ToLocalTime().ToString("yyyy/MM/dd") ?? "未設定";
                return Result.Failure<bool>(
                    Error.Validation("LABSUPPORT_PERIOD_ENDED", $"支援期間已結束（迄日 {ended}），無法直接恢復。請編輯並重新設定支援期間。"));
            }

            // 撤銷期間人員的主要實驗室可能已變動：恢復時重新檢核（有主要實驗室、同實驗室別）
            var homeLabId = await _context.Set<UserLabMapping>()
                .AsNoTracking()
                .Where(x => x.UserId == request.UserId && x.IsActive && x.AssignmentType == LabAssignmentType.Primary)
                .Select(x => (int?)x.LabId)
                .FirstOrDefaultAsync(cancellationToken);

            var ids = new List<int> { request.LabId };
            if (homeLabId.HasValue) ids.Add(homeLabId.Value);
            var organizations = await _orgContext.Organizations
                .AsNoTracking()
                .Include(o => o.Parent)
                .Where(o => ids.Contains(o.Id))
                .ToDictionaryAsync(o => o.Id, cancellationToken);

            if (LabSupportRules.CheckCategory(homeLabId, request.LabId, organizations) is { } failure)
            {
                return Result.Failure<bool>(Error.Validation(failure.Code, failure.Message));
            }

            mapping.Reactivate(request.OperatorId);
            await _context.SaveChangesAsync(cancellationToken);

            _logger.LogInformation("[LabSupport-Restore] 已恢復實驗室支援。UserId: {UserId}, LabId: {LabId}, Operator: {Operator}",
                request.UserId, request.LabId, request.OperatorId);
            return Result.Success(true);
        }
    }
}
