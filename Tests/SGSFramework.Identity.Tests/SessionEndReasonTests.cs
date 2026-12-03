using SGSFramework.AuthTokenBucket.Models;
using Xunit;

namespace SGSFramework.Identity.Tests;

/// <summary>
/// 工作階段失效原因的分類：RiskReason 文字由多處寫入，這裡鎖住「寫入端字串」與「判斷端」的一致性，
/// 避免日後改了其中一邊，前端顯示的登入逾時文案就悄悄錯誤。
/// </summary>
public class SessionEndReasonTests
{
    [Fact]
    public void Row_missing_is_NotFound()
        => Assert.Equal(SessionEndReason.NotFound, SessionRiskReasons.Classify(false, false, null));

    [Fact]
    public void Frozen_wins_over_any_reason_text()
        => Assert.Equal(SessionEndReason.AccountLocked,
            SessionRiskReasons.Classify(true, true, SessionRiskReasons.LoggedOutDevice));

    [Theory]
    [InlineData(SessionRiskReasons.LoggedOutDevice, SessionEndReason.LoggedOut)]
    [InlineData(SessionRiskReasons.LoggedOutAll, SessionEndReason.LoggedOut)]
    [InlineData(SessionRiskReasons.RevokedRemote, SessionEndReason.RevokedRemotely)]
    [InlineData(SessionRiskReasons.ReplayTerminated, SessionEndReason.ReplayDetected)]
    public void Fixed_reason_texts_are_classified(string text, SessionEndReason expected)
        => Assert.Equal(expected, SessionRiskReasons.Classify(true, false, text));

    [Fact]
    public void Device_limit_eviction_text_with_number_is_classified()
        => Assert.Equal(SessionEndReason.EvictedByDeviceLimit,
            SessionRiskReasons.Classify(true, false, $"{SessionRiskReasons.EvictedPrefix}：超越最大裝置限制 (7)。"));

    [Fact]
    public void Revoke_others_text_with_device_id_is_classified()
        => Assert.Equal(SessionEndReason.RevokedRemotely,
            SessionRiskReasons.Classify(true, false, $"{SessionRiskReasons.RevokedOthersPrefix}：除當前裝置 [abc] 之外強制撤銷。"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("未知的事由")]
    public void Unrecognised_or_empty_reason_is_Unknown(string? text)
        => Assert.Equal(SessionEndReason.Unknown, SessionRiskReasons.Classify(true, false, text));

    [Fact]
    public void Expired_alive_row_without_reason_is_Expired()
        => Assert.Equal(SessionEndReason.Expired, SessionRiskReasons.Classify(true, false, null, isExpired: true));

    [Fact]
    public void Expired_row_with_unrecognised_reason_is_Expired()
        => Assert.Equal(SessionEndReason.Expired, SessionRiskReasons.Classify(true, false, "未知的事由", isExpired: true));

    [Fact]
    public void Explicit_reason_wins_over_expiry()
    {
        // 已被登出的工作階段即使也過期，仍應回報「登出」而非「閒置過久」
        Assert.Equal(SessionEndReason.LoggedOut,
            SessionRiskReasons.Classify(true, false, SessionRiskReasons.LoggedOutDevice, isExpired: true));
        Assert.Equal(SessionEndReason.AccountLocked,
            SessionRiskReasons.Classify(true, true, null, isExpired: true));
    }

    [Fact]
    public void Missing_row_is_NotFound_even_if_expired_flag_set()
        => Assert.Equal(SessionEndReason.NotFound, SessionRiskReasons.Classify(false, false, null, isExpired: true));

    [Fact]
    public void Rejected_exception_keeps_legacy_message_and_carries_reason()
    {
        var ex = new SessionRefreshRejectedException(SessionEndReason.LoggedOut);

        // 既有以訊息比對的 catch 篩選條件必須持續有效
        Assert.Equal("ACCOUNT_FROZEN_OR_INVALID_SESSION", ex.Message);
        Assert.Equal(SessionEndReason.LoggedOut, ex.Reason);
    }
}
