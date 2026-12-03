# SGS.Modules.MODCODE（MODNAME）

MODDESC

## 結構

| 專案 | 內容 |
| --- | --- |
| `Module.MODCODE`（SGS.Modules.MODCODE） | Controller（`api/v1/modlower/...`）、`ModuleModPascalInitializer`、`[assembly: Module]` |
| `Module.MODCODE.Application` | Use Case / Service、DI 擴充 |
| `Module.MODCODE.Infrastructure` | `MODCODEDbContext`（schema `modlower`）、EF 設定、`ModPascalMigrationService`、Migrations |
| `Module.MODCODE.Tests` | xUnit + FluentAssertions |

## 建立後步驟

1. 將專案加入 `SGSFramework.slnx`（參考 `slnx-fragment.txt`）。
2. 產生初始 Migration：`dotnet ef migrations add MODCODEDB_Initial --project Modules/MODCODE/Module.MODCODE.Infrastructure`（EF 工具遇 VS 鎖定時請用 Release 組態）。
3. 新增 `docs/sql/<日期>_grant_modlower_schema.sql`（授予執行期帳號 DML 權限）。
4. 建置 Module 專案，輸出會自動複製至 `Host/PhysLIMS.API/bin/<Configuration>/net10.0/plugins/`。
5. 第三方套件不得放入 plugins（簽章驗證會隔離），改由 Host 主程式目錄提供。
6. 權限代碼 `MODCODE.*` 需於角色治理中授權；時間一律使用 `TimeProvider`，不得使用 `DateTime.Now`。
