using SGSFramework.Core.Abstractions.Attributes;

// 標記 ORG 模組 Assembly 層級 (預設排序 Order = 10)
[assembly: Module("ORG", "SGS.Modules.ORG", "組織管理", Icon = "fa-solid fa-sitemap", Order = 10, Domain = "實驗室領域類", DomainOrder = 2, Description = "實驗室、組織與使用者歸屬維護，含實驗室支援")]