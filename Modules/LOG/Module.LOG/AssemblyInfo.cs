using SGSFramework.Core.Abstractions.Attributes;

// 標記 LOG 日誌模組 Assembly 層級（ModuleCode 同時決定 DbContext 預設 schema = log）
[assembly: Module("LOG", "SGS.Modules.LOG", "日誌管理", Icon = "fa-solid fa-clipboard-list", Order = 32, Domain = "資訊系統領域類", DomainOrder = 1, Description = "系統日誌、稽核與安全日誌的獨立日誌庫管理與查詢")]
