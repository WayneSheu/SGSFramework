# SGS.Modules.PUR（採購模組）

模組說明

## 結構

| 專案 | 內容 |
| --- | --- |
| `Module.PUR`（SGS.Modules.PUR） | Controller（`api/v1/pur/...`）、`ModulePurInitializer`、`[assembly: Module]` |
| `Module.PUR.Application` | MediatR 指令 / 查詢與 Handler（`Features\Samples`）、DTO、DI 擴充 |
| `Module.PUR.Infrastructure` | `PURDbContext`（schema `pur`）、EF 設定、`PurMigrationService`、Migrations；固定參考 `SGSFramework.Core`、`SGSFramework.ModulePlugin`、`SGSFramework.Persistent` |
| `Module.PUR.Tests` | xUnit + FluentAssertions |

## 建立後步驟

1. 將專案加入 `SGSFramework.slnx`（參考 `slnx-fragment.txt`）。
2. **由 Host 參考本模組**：把 `host-reference-fragment.txt` 的 `ProjectReference` 加入 `Host/PhysLIMS.API/PhysLIMS.API.csproj`（與 ORG、RPT、FMS... 並列）。這樣建置 / 偵錯 API 時會連帶建置模組並複製到 plugins，模組使用的第三方套件也會由 Host 主程式目錄提供。
3. 產生初始 Migration：預設專案與**啟動專案都選** `SGS.Modules.PUR.Infrastructure`（不要用 `PhysLIMS.API`），組態用 Release。
   - Package Manager Console：`Add-Migration PURDB_Initial -Context PURDbContext -Project SGS.Modules.PUR.Infrastructure -StartupProject SGS.Modules.PUR.Infrastructure`
   - 命令列：`dotnet ef migrations add PURDB_Initial --project Modules/PUR/Module.PUR.Infrastructure --configuration Release`
4. 新增 `docs/sql/<日期>_grant_pur_schema.sql`（授予執行期帳號 DML 權限）。
5. 建置 Module 專案，輸出會自動複製至 `Host/PhysLIMS.API/bin/<Configuration>/net10.0/plugins/`。
6. 第三方套件不得放入 plugins（簽章驗證會隔離），改由 Host 主程式目錄提供。
7. 權限代碼 `PUR.*` 需於角色治理中授權；時間一律使用 `TimeProvider`，不得使用 `DateTime.Now`。
