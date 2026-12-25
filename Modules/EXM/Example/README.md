# SGS.Modules.Example（API範例）

模組說明

## 結構

| 專案 | 內容 |
| --- | --- |
| `Module.Example`（SGS.Modules.Example） | Controller（`api/v1/example/...`）、`ModuleExampleInitializer`、`[assembly: Module]` |
| `Module.Example.Application` | MediatR 指令 / 查詢與 Handler（`Features\Samples`）、DTO、DI 擴充 |
| `Module.Example.Infrastructure` | `ExampleDbContext`（schema `example`）、EF 設定、`ExampleMigrationService`、Migrations；固定參考 `SGSFramework.Core`、`SGSFramework.ModulePlugin`、`SGSFramework.Persistent` |
| `Module.Example.Tests` | xUnit + FluentAssertions |

## 建立後步驟

1. 將專案加入 `SGSFramework.slnx`（參考 `slnx-fragment.txt`）。
2. **由 Host 參考本模組**：把 `host-reference-fragment.txt` 的 `ProjectReference` 加入 `Host/PhysLIMS.API/PhysLIMS.API.csproj`（與 ORG、RPT、FMS... 並列）。這樣建置 / 偵錯 API 時會連帶建置模組並複製到 plugins，模組使用的第三方套件也會由 Host 主程式目錄提供。
3. 產生初始 Migration：預設專案與**啟動專案都選** `SGS.Modules.Example.Infrastructure`（不要用 `PhysLIMS.API`），組態用 Release。
   - Package Manager Console：`Add-Migration ExampleDB_Initial -Context ExampleDbContext -Project SGS.Modules.Example.Infrastructure -StartupProject SGS.Modules.Example.Infrastructure`
   - 命令列：`dotnet ef migrations add ExampleDB_Initial --project Modules/Example/Module.Example.Infrastructure --configuration Release`
3a. 範例附件 API（分頁列表 / 上傳 / 下載）需要檔案管理（FMS）：把 `fms-category-fragment.json` 的分類加入 Host `appsettings.json` 的 `FileManagement:Categories`（分類代碼需與 `UploadSampleAttachmentCommandHandler.FileCategory` 一致）。FMS 未安裝時上傳 / 下載回 503。
4. 新增 `docs/sql/<日期>_grant_example_schema.sql`（授予執行期帳號 DML 權限）。
5. 建置 Module 專案，輸出會自動複製至 `Host/PhysLIMS.API/bin/<Configuration>/net10.0/plugins/`。
6. 第三方套件不得放入 plugins（簽章驗證會隔離），改由 Host 主程式目錄提供。
7. 權限代碼 `Example.*` 需於角色治理中授權；時間一律使用 `TimeProvider`，不得使用 `DateTime.Now`。
