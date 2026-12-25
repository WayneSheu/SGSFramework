using Microsoft.EntityFrameworkCore;
using SGS.Modules.MTG.Application.Contracts;
using SGS.Modules.MTG.Application.Rules;
using SGS.Modules.MTG.Infrastructure.Dbcontexts;
using SGSFramework.Core.ProjectContracts;

namespace SGS.Modules.MTG.Application.Services;

/// <summary>把 <see cref="MeetingAccessRules"/> 接上資料庫與 PMS 專案可見範圍。</summary>
public sealed class MeetingAccessService(MTGDbContext db, IMeetingProjectLookup projects)
{
    /// <summary>
    /// 目前使用者能否存取這場會議。會議不存在回傳 true（交給後續流程回報原本的 404，不改變既有錯誤行為）。
    /// </summary>
    public async Task<bool> CanAccessAsync(Guid meetingId, ProjectScope scope, CancellationToken ct)
    {
        var projectId = await db.Meetings.AsNoTracking().Where(m => m.Id == meetingId).Select(m => m.ProjectId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (projectId is not { } id) return true;
        var visible = await VisibleAsync([id], scope, ct).ConfigureAwait(false);
        return MeetingAccessRules.IsVisible(id, visible, projects.IsAvailable);
    }

    /// <summary>從給定的專案識別碼中，找出目前使用者看得到的那些。</summary>
    public async Task<IReadOnlySet<Guid>> VisibleAsync(IReadOnlyCollection<Guid> projectIds, ProjectScope scope, CancellationToken ct)
    {
        if (projectIds.Count == 0 || !projects.IsAvailable) return new HashSet<Guid>();
        var found = await projects.GetManyAsync(scope.UserId, scope.ViewAll, projectIds, ct).ConfigureAwait(false);
        return found.Keys.ToHashSet();
    }

    public bool ProjectsAvailable => projects.IsAvailable;
}
