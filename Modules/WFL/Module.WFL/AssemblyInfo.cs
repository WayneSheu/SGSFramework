using SGSFramework.Core.Abstractions.Attributes;

// 標記 WFL 模組 Assembly 層級（ModuleLoader 依此註冊選單 / 功能）
[assembly: Module("WFL", "SGS.Modules.WFL", "工作流程", Icon = "fa-solid fa-diagram-project", Order = 37, Domain = "資訊系統領域類", DomainOrder = 1, Description = "工作流程引擎：流程定義與版本、多關卡簽核、職務代理、核決矩陣、待辦與時間軸")]
