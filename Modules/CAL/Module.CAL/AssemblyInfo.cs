using SGSFramework.Core.Abstractions.Attributes;

// 標記 CAL 行事曆管理模組 Assembly 層級
[assembly: Module("CAL", "SGS.Modules.CAL", "行事曆管理", Icon = "fa-solid fa-calendar-days", Order = 33, Domain = "一般功能類", DomainOrder = 3, Description = "假日與補班日維護、工作日曆唯一來源，供排程與時程計算使用")]
