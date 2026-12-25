namespace SGS.Modules.MTG.Application.Rules;

/// <summary>內網位址白名單：委派給 Core 的 <see cref="SGSFramework.Core.Ai.InternalUrlRules"/>（單一來源，不再各自維護複本）。</summary>
public static class InternalUrlRules
{
    /// <summary>只允許本機或內網：http/https、loopback、私有網段或單一標籤主機名，且不得含帳密。</summary>
    public static bool IsAllowed(string? url) => SGSFramework.Core.Ai.InternalUrlRules.IsAllowed(url);
}
