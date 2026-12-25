using Microsoft.EntityFrameworkCore;
using SGS.Modules.MTG.Application.Contracts;
using SGS.Modules.MTG.Application.Rules;
using SGS.Modules.MTG.Infrastructure.Dbcontexts;
using SGSFramework.Core.ProjectContracts;

namespace SGS.Modules.MTG.Application.Services;

/// <summary>
/// Core <see cref="IMeetingTranscriptSource"/> 的 MTG 實作（供 AI 需求分析 REQ 讀取訪談逐字稿）。
/// 沿用 <see cref="MeetingAccessService"/> 的專案可見性：關聯專案而看不到的會議一律回 404（防 IDOR）。
/// 逐字稿以校正文字優先，<c>seg{序號}</c> 作為需求條目的來源引用。
/// </summary>
public sealed class MeetingTranscriptSource(MTGDbContext db, MeetingAccessService access) : IMeetingTranscriptSource
{
    public const int MaxSearch = 50;

    public bool IsAvailable => true;

    public static string SegmentRef(int seq) => $"seg{seq}";

    public async Task<IReadOnlyList<MeetingSourceSummary>> SearchAsync(Guid userId, bool viewAll, string? keyword, int max, CancellationToken cancellationToken = default)
    {
        var take = Math.Clamp(max, 1, MaxSearch);
        var query = db.Meetings.AsNoTracking().Where(m => m.Segments.Any());
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var k = keyword.Trim();
            query = query.Where(m => m.Title.Contains(k));
        }

        // 多取一些再依專案可見性過濾，避免過濾後不足
        var rows = await query.OrderByDescending(m => m.MeetingTimeUtc).Take(take * 3)
            .Select(m => new
            {
                m.Id, m.Title, m.MeetingTimeUtc, m.ProjectId,
                Count = m.Segments.Count,
                HasMinutes = m.MinutesVersions.Any()
            })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var projectIds = rows.Select(r => r.ProjectId).OfType<Guid>().Distinct().ToList();
        var visible = await access.VisibleAsync(projectIds, new ProjectScope(userId, viewAll), cancellationToken).ConfigureAwait(false);

        return rows.Where(r => MeetingAccessRules.IsVisible(r.ProjectId, visible, access.ProjectsAvailable))
            .Take(take)
            .Select(r => new MeetingSourceSummary(r.Id, r.Title, r.MeetingTimeUtc, r.ProjectId, r.Count, r.HasMinutes))
            .ToList();
    }

    public async Task<IntegrationResult<MeetingTranscript>> GetAsync(Guid userId, bool viewAll, Guid meetingId, CancellationToken cancellationToken = default)
    {
        var meeting = await db.Meetings.AsNoTracking().Where(m => m.Id == meetingId)
            .Select(m => new { m.Id, m.Title, m.MeetingTimeUtc, m.ProjectId })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (meeting is null || !await access.CanAccessAsync(meetingId, new ProjectScope(userId, viewAll), cancellationToken).ConfigureAwait(false))
            return IntegrationResult<MeetingTranscript>.Failure("會議不存在。", 404);

        var lines = await db.TranscriptSegments.AsNoTracking().Where(s => s.MeetingId == meetingId).OrderBy(s => s.Seq)
            .Select(s => new { s.Seq, s.Speaker, s.StartSeconds, Text = s.CorrectedText ?? s.Text })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (lines.Count == 0) return IntegrationResult<MeetingTranscript>.Failure("此會議尚無逐字稿。", 422);

        var minutes = await db.MeetingMinutes.AsNoTracking().Where(m => m.MeetingId == meetingId)
            .OrderByDescending(m => m.Version).Select(m => m.Markdown)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        return IntegrationResult<MeetingTranscript>.Success(new MeetingTranscript(
            meeting.Id, meeting.Title, meeting.MeetingTimeUtc, meeting.ProjectId,
            lines.Select(l => new MeetingTranscriptLine(SegmentRef(l.Seq), l.Speaker, l.StartSeconds, l.Text)).ToList(),
            minutes));
    }
}
