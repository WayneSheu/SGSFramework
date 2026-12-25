using SGSFramework.Core.Abstractions.Attributes;

// 標記 DFM 模組 Assembly 層級（ModuleLoader 依此註冊選單 / 功能）
[assembly: Module("DFM", "SGS.Modules.DFM", "動態表單", Icon = "fa-solid fa-file-pen", Order = 36, Domain = "資訊系統領域類", DomainOrder = 1, Description = "動態表單引擎：表單設計器、版本發佈（Maker-Checker）、填寫與提交紀錄")]
