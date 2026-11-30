using SGSFramework.Core.Abstractions.Attributes;

// 標記 FMS 模組 Assembly 層級
[assembly: Module("FMS", "SGS.Modules.FMS", "檔案管理", Icon = "fa-solid fa-folder-open", Order = 30, Domain = "一般功能類", DomainOrder = 3, Description = "檔案上傳下載、加密儲存（NAS、S3、Azure）、浮水印與存取稽核")]
