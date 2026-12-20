using SGS.Modules.QTN.Application.Contracts;
using SGS.Modules.QTN.Application.Rules;
using SGSFramework.Core.ProjectContracts;

namespace SGS.Modules.QTN.Application.Services;

/// <summary>
/// Core 契約 <see cref="IRequirementQuoteDraft"/> 的 QTN 實作（取代 Core 的 <see cref="NullRequirementQuoteDraft"/>）：
/// 將 REQ 凍結基準轉成報價草稿，邏輯全數委派 <see cref="QuoteService.CreateFromRequirementAsync"/>（沿用單號、驗證、商機權限與稽核軌跡）。
/// 跨模組呼叫沒有 HTTP 權限碼，呼叫者以「僅工時」欄位權限建立（不讀寫成本／牌價，費率取主檔快照預設值）。
/// </summary>
public sealed class RequirementQuoteDraftService(QuoteService quotes) : IRequirementQuoteDraft
{
    public bool IsAvailable => true;

    public async Task<IntegrationResult<RequirementQuoteResult>> CreateDraftAsync(RequirementQuoteRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = string.IsNullOrWhiteSpace(request.Actor) ? request.UserId.ToString() : request.Actor.Trim();
        var caller = new QtnCaller(request.UserId, actor, null, QuoteFieldAccess.EffortOnly, CanEditEstimate: false, CanEditPrice: false);

        var result = await quotes.CreateFromRequirementAsync(caller, request, cancellationToken).ConfigureAwait(false);
        if (result.Error is { } error) return IntegrationResult<RequirementQuoteResult>.Failure(error.Detail, error.Status);
        return result.Value is { } value
            ? IntegrationResult<RequirementQuoteResult>.Success(value)
            : IntegrationResult<RequirementQuoteResult>.Failure("報價草稿建立結果遺失。", 500);
    }
}
