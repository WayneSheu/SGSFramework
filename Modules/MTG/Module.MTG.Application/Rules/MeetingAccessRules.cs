namespace SGS.Modules.MTG.Application.Rules;

/// <summary>
/// 會議資料的專案可見性（純規則）：沒有關聯專案的會議不受限制（桌面端建立的會議、跨部門週會）；
/// 有關聯專案的會議，只有「看得到該專案」的人（專案成員，或具 PMS.PROJECT.ADMIN）能存取，其餘一律視為不存在（404），
/// 與 PMS 的「非成員一律 404」一致，避免從會議端點繞過專案成員資格讀到逐字稿、紀要、音檔與待辦。
/// </summary>
public static class MeetingAccessRules
{
    /// <summary>
    /// 這場會議對目前使用者是否可見。
    /// </summary>
    /// <param name="projectId">會議關聯的專案；null＝一般會議。</param>
    /// <param name="visibleProjectIds">目前使用者看得到的專案（只需包含 <paramref name="projectId"/> 即可判斷）。</param>
    /// <param name="projectsAvailable">PMS 是否已安裝。未安裝時無從判斷成員資格，維持原行為（可見），不因模組缺席讓會議消失。</param>
    public static bool IsVisible(Guid? projectId, IReadOnlySet<Guid> visibleProjectIds, bool projectsAvailable)
    {
        ArgumentNullException.ThrowIfNull(visibleProjectIds);
        if (projectId is not { } id) return true;
        if (!projectsAvailable) return true;
        return visibleProjectIds.Contains(id);
    }
}
