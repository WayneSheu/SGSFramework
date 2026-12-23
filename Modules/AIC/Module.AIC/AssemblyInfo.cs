using SGSFramework.Core.Abstractions.Attributes;

// 標記 AIC AI 算力排程模組 Assembly 層級
[assembly: Module("AIC", "SGS.Modules.AIC", "AI 算力排程", Icon = "fa-solid fa-microchip", Order = 38, Domain = "資訊系統領域類", DomainOrder = 1, Description = "本機 AI 算力優先序排程、會議互斥鎖與狀態管理")]
