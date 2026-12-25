using SGSFramework.Core.Abstractions.Attributes;

// 標記 MODCODE 模組 Assembly 層級（ModuleLoader 依此註冊選單 / 功能）
[assembly: Module("MODCODE", "SGS.Modules.MODCODE", "MODNAME", Icon = "MODICON", Order = MODORDER, Domain = "MODDOMAIN", DomainOrder = 1, Description = "MODDESC")]
