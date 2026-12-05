using SGSFramework.Core.Abstractions.Attributes;

// 標記 Example 模組 Assembly 層級（ModuleLoader 依此註冊選單 / 功能）
[assembly: Module("Example", "SGS.Modules.Example", "API範例", Icon = "fa-solid fa-puzzle-piece", Order = 99, Domain = "資訊系統領域類", DomainOrder = 1, Description = "模組說明")]
