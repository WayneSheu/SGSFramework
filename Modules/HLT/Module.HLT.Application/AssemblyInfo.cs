using SGSFramework.Core.Abstractions.Attributes;

// 標記 HLT 健康監控模組 Assembly 層級
[assembly: Module("HLT", "SGS.Modules.HLT", "健康監控", Icon = "fa-solid fa-heart-pulse", Order = 32, Domain = "資訊系統領域類", DomainOrder = 1, Description = "系統健康探針、歷史趨勢與狀態轉換告警")]
