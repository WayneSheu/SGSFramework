using System.ComponentModel.DataAnnotations;

namespace SGS.Modules.REQ.Application.Options;

/// <summary>
/// AnythingLLM 向量庫介接（section <c>Requirements:AnythingLlm</c>）。預設關閉；
/// <see cref="ApiKey"/> 只能由環境變數 <c>Requirements__AnythingLlm__ApiKey</c> 注入，不得寫入版控設定檔。
/// </summary>
public sealed class AnythingLlmOptions : IValidatableObject
{
    public const string SectionName = "Requirements:AnythingLlm";

    public bool Enabled { get; set; }

    /// <summary>僅允許內網／本機位址（例：http://anythingllm:3001）。</summary>
    public string? BaseUrl { get; set; }

    [Required, RegularExpression("^[a-z0-9-]{1,64}$")]
    public string Workspace { get; set; } = "contract-sow-baselines";

    public string? ApiKey { get; set; }

    [Range(5, 300)]
    public int TimeoutSeconds { get; set; } = 60;

    /// <summary>單筆同步失敗的重試上限（Outbox 指數退避）。</summary>
    [Range(1, 50)]
    public int MaxRetries { get; set; } = 8;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!Enabled) yield break;
        if (!SGSFramework.Core.Ai.InternalUrlRules.IsAllowed(BaseUrl))
            yield return new ValidationResult("AnythingLlm 啟用時 BaseUrl 必須是本機或內網位址。", [nameof(BaseUrl)]);
        if (string.IsNullOrWhiteSpace(ApiKey))
            yield return new ValidationResult("AnythingLlm 啟用時須以環境變數 Requirements__AnythingLlm__ApiKey 提供 ApiKey。", [nameof(ApiKey)]);
    }
}
