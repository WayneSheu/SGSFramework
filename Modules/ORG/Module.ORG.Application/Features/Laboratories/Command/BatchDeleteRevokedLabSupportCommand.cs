using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.Abstractions.Permissions.Identities;

namespace SGS.Modules.ORG.Application.Features.Laboratories.Command
{
    /// <summary>批次刪除的單筆（人員 + 支援實驗室）</summary>
    public sealed record BatchDeleteLabSupportKey(Guid UserId, int LabId);

    /// <summary>
    /// 批次永久刪除「已撤銷」的實驗室支援紀錄（全有全無：任一筆不符資格即整批不刪除）。
    /// 與單筆刪除同一規則：僅限支援類別且已撤銷；並一併刪除各筆的實驗室專屬權限。
    /// </summary>
    public sealed record BatchDeleteRevokedLabSupportCommand(IReadOnlyList<BatchDeleteLabSupportKey> Items, string? OperatorId = null)
        : IRequest<LabSupportBatchDeleteResult>;

    public sealed record LabSupportBatchDeleteItemResult(int Index, bool Succeeded, string? Error);

    /// <param name="Deleted">實際刪除的支援紀錄筆數；失敗時為 0</param>
    /// <param name="PermissionsDeleted">一併刪除的實驗室專屬權限筆數</param>
    public sealed record LabSupportBatchDeleteResult(
        bool Succeeded, string Message, int Deleted, int PermissionsDeleted, List<LabSupportBatchDeleteItemResult> Items);

    public sealed class BatchDeleteRevokedLabSupportCommandHandler
        : IRequestHandler<BatchDeleteRevokedLabSupportCommand, LabSupportBatchDeleteResult>
    {
        public const int MaxItems = 200;

        private readonly DbContext _context;
        private readonly ILogger<BatchDeleteRevokedLabSupportCommandHandler> _logger;

        public BatchDeleteRevokedLabSupportCommandHandler(DbContext context, ILogger<BatchDeleteRevokedLabSupportCommandHandler> logger)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public async Task<LabSupportBatchDeleteResult> Handle(BatchDeleteRevokedLabSupportCommand request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);

            var items = request.Items ?? [];
            if (items.Count == 0) return Fail("請至少選擇一筆。");
            if (items.Count > MaxItems) return Fail($"單次最多 {MaxItems} 筆，目前 {items.Count} 筆。");

            var userIds = items.Select(i => i.UserId).Where(id => id != Guid.Empty).Distinct().ToList();
            var mappings = await _context.Set<UserLabMapping>()
                .Where(x => userIds.Contains(x.UserId))
                .ToListAsync(cancellationToken);

            var results = new List<LabSupportBatchDeleteItemResult>(items.Count);
            var seen = new HashSet<(Guid, int)>();
            var toDelete = new List<UserLabMapping>();

            for (var index = 0; index < items.Count; index++)
            {
                var item = items[index];
                string? error = null;

                if (item.UserId == Guid.Empty || item.LabId <= 0) error = "人員與支援實驗室為必填。";
                else if (!seen.Add((item.UserId, item.LabId))) error = "批次內重複。";
                else
                {
                    var mapping = mappings.FirstOrDefault(m => m.UserId == item.UserId && m.LabId == item.LabId);
                    if (mapping is null) error = "找不到此支援紀錄，可能已被刪除。";
                    else if (mapping.AssignmentType != LabAssignmentType.Support) error = "僅能刪除歸屬類別為「支援」的紀錄。";
                    else if (mapping.IsActive) error = "此支援尚未撤銷，請先撤銷後再刪除。";
                    else toDelete.Add(mapping);
                }

                results.Add(new LabSupportBatchDeleteItemResult(index, error is null, error));
            }

            var failed = results.Count(r => !r.Succeeded);
            if (failed > 0)
            {
                return new LabSupportBatchDeleteResult(false, $"有 {failed} 筆不符合刪除條件，整批未刪除。", 0, 0, results);
            }

            using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                var pairs = toDelete.Select(m => (m.UserId, m.LabId)).ToHashSet();
                var candidatePermissions = await _context.Set<UserLabPermission>()
                    .Where(p => userIds.Contains(p.UserId))
                    .ToListAsync(cancellationToken);
                var permissions = candidatePermissions.Where(p => pairs.Contains((p.UserId, p.LabId))).ToList();

                _context.Set<UserLabPermission>().RemoveRange(permissions);
                _context.Set<UserLabMapping>().RemoveRange(toDelete);

                await _context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                _logger.LogWarning(
                    "[LabSupport-BatchDelete] 已批次永久刪除已撤銷的實驗室支援。筆數: {Count}, 一併刪除專屬權限 {PermissionCount} 筆, Operator: {Operator}",
                    toDelete.Count, permissions.Count, request.OperatorId);

                return new LabSupportBatchDeleteResult(true, $"已刪除 {toDelete.Count} 筆已撤銷的實驗室支援。", toDelete.Count, permissions.Count, results);
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                _logger.LogError(ex, "[LabSupport-BatchDelete] 批次刪除失敗，整批已回復。");
                return new LabSupportBatchDeleteResult(false, $"批次刪除失敗，整批已回復：{ex.Message}", 0, 0, results);
            }
        }

        private static LabSupportBatchDeleteResult Fail(string message) => new(false, message, 0, 0, []);
    }
}
