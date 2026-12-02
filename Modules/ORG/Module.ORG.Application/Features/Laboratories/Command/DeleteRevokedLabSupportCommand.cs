using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.Abstractions.Permissions.Identities;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Results;

namespace SGS.Modules.ORG.Application.Features.Laboratories.Command
{
    /// <summary>
    /// 永久刪除「已撤銷」的實驗室支援紀錄。
    /// 僅限歸屬類別為支援且已撤銷（IsActive = false）者；進行中、尚未開始或已到期但仍啟用的支援須先撤銷。
    /// </summary>
    public sealed record DeleteRevokedLabSupportCommand(Guid UserId, int LabId, string? OperatorId = null)
        : IRequest<Result<int>>;

    /// <summary>
    /// 刪除支援紀錄時，一併刪除該人員在該實驗室的「實驗室專屬權限」(UserLabPermission)：
    /// 撤銷時這些權限仍保留，若不一併清除，日後同一人再被指派支援，舊權限會無聲恢復。
    /// 回傳值為一併刪除的專屬權限筆數。
    /// </summary>
    public sealed class DeleteRevokedLabSupportCommandHandler : IRequestHandler<DeleteRevokedLabSupportCommand, Result<int>>
    {
        private readonly DbContext _context;
        private readonly ILogger<DeleteRevokedLabSupportCommandHandler> _logger;

        public DeleteRevokedLabSupportCommandHandler(DbContext context, ILogger<DeleteRevokedLabSupportCommandHandler> logger)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public async Task<Result<int>> Handle(DeleteRevokedLabSupportCommand request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);

            if (request.UserId == Guid.Empty || request.LabId <= 0)
            {
                return Result.Failure<int>(
                    Error.Validation("LABSUPPORT_INVALID_PARAMS", "參數無效：UserId 與 LabId 必須為合法數值。"));
            }

            var mapping = await _context.Set<UserLabMapping>()
                .FirstOrDefaultAsync(x => x.UserId == request.UserId && x.LabId == request.LabId, cancellationToken);

            if (mapping is null)
            {
                return Result.Failure<int>(
                    Error.NotFound("LABSUPPORT_NOT_FOUND", "找不到該人員與實驗室的支援紀錄，可能已被刪除。"));
            }

            // 防護：此端點只刪「支援」類別，避免誤刪主要 / 兼任歸屬
            if (mapping.AssignmentType != LabAssignmentType.Support)
            {
                return Result.Failure<int>(
                    Error.Validation("LABSUPPORT_NOT_SUPPORT_TYPE", "僅能刪除歸屬類別為「支援」的紀錄；主要與兼任請至使用者管理維護。"));
            }

            // 防護：進行中（仍啟用）的支援須先撤銷，不可直接刪除
            if (mapping.IsActive)
            {
                return Result.Failure<int>(
                    Error.Validation("LABSUPPORT_NOT_REVOKED", "僅能刪除已撤銷的支援紀錄，請先撤銷此支援。"));
            }

            using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                var labPermissions = await _context.Set<UserLabPermission>()
                    .Where(x => x.UserId == request.UserId && x.LabId == request.LabId)
                    .ToListAsync(cancellationToken);

                _context.Set<UserLabPermission>().RemoveRange(labPermissions);
                _context.Set<UserLabMapping>().Remove(mapping);

                await _context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                _logger.LogWarning(
                    "[LabSupport-Delete] 已永久刪除已撤銷的實驗室支援紀錄。UserId: {UserId}, LabId: {LabId}, 一併刪除專屬權限 {PermissionCount} 筆, Operator: {Operator}",
                    request.UserId, request.LabId, labPermissions.Count, request.OperatorId);

                return Result.Success(labPermissions.Count);
            }
            catch (DbUpdateException ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                _logger.LogError(ex, "[LabSupport-Delete] 刪除支援紀錄失敗。UserId: {UserId}, LabId: {LabId}", request.UserId, request.LabId);
                return Result.Failure<int>(
                    Error.Unexpected("LABSUPPORT_DELETE_DB_ERROR", $"刪除支援紀錄時資料庫寫入失敗：{ex.Message}"));
            }
        }
    }
}
