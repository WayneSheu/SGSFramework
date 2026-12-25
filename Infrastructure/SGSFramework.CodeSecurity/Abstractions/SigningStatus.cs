using System;
using System.Collections.Generic;
using System.Text;

namespace SGSFramework.CodeSecurity.Abstractions
{
    /// <summary>
    /// 簽署處理狀態
    /// </summary>
    /// <remarks>
    /// 本組件為獨立發行的 NuGet 套件、不依賴 SGSFramework.Core，因此不標記 [StatusEnum]，不納入系統狀態清單 API。
    /// </remarks>
    public enum SigningStatus { Pending, Success, Failed, ValidationError }
}
