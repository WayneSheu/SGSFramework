---
name: security-audit
description: "執行企業級 .NET 與 C# 程式碼及供應鏈資安總體檢，對齊 Fortify SAST、SonarQube、OWASP ASVS 與 ISO 27001 紅線，並自動產出標準資安審查報告歸檔至 Google 雲端硬碟。"
---

\# 企業級 .NET 資安與弱掃合規體檢技能 (`/security-audit`)



當使用者要求「執行資安體檢」、「全模組資安審查」、「弱掃檢核」或呼叫 `/security-audit` 時，必須嚴格依照以下 4 個階段執行，嚴禁跳過任何檢核項目：



\## 階段一：盤點目標範圍（模組與檔案定位）

1\. 確認本次體檢範圍是「全解決方案（如所有 `SGS.Modules.\*` 專案）」或「指定單一模組／檔案」。

2\. 列出本次掃描涵蓋之所有 `.csproj` 與關鍵 `.cs` 檔案清單，確保無遺漏任何對外 API 端點（Controller / Minimal API）與資料存取層（Repository / DbContext）。



\## 階段二：六大資安與弱掃紅線逐項掃描（SAST 深度檢核）

針對範圍內所有程式碼，逐一檢核以下 6 大高風險類別並記錄精準的\*\*檔案相對路徑與行號\*\*：



1\. \*\*存取控制與多租戶隔離（Broken Access Control / IDOR）\*\*

&#x20;  - 檢查所有 API 端點是否明確掛載 `\[Authorize]` 或 `.RequireAuthorization()`（確認無誤開 `\[AllowAnonymous]`）。

&#x20;  - 檢查資料查詢與異動是否強制綁定已驗證之 `TenantId`（嚴禁直接信任用戶端傳入的未驗證租戶參數）。

&#x20;  - 檢查管理員端點（`/api/admin/\*`）是否具備高強度授權原則與獨立限流保護。

2\. \*\*注入攻擊與路徑遍歷防禦（Injection \& Path Traversal — CWE-89 / CWE-22）\*\*

&#x20;  - 檢查所有資料庫操作是否採用 EF Core 參數化查詢（嚴禁字串插值 `$""` 或拼接組合 SQL）。

&#x20;  - 檢查所有檔案上傳、下載與讀寫邏輯，是否皆使用 `Path.GetFileName` 剝除目錄層級，並經過白名單根目錄與 `Path.GetFullPath` 邊界檢核。

&#x20;  - 檢查是否誤用不安全的反序列化設定（如 `BinaryFormatter` 或 `TypeNameHandling.All`）。

3\. \*\*例外處理、去敏治理與錯誤格式（Information Exposure — CWE-209 / RFC 9457）\*\*

&#x20;  - 嚴禁出現空白 `catch (Exception) { }` 吞掉例外。

&#x20;  - 檢查所有對外錯誤回應是否統一採用 RFC 9457 `ProblemDetails`（`application/problem+json`）並包含 `traceId`，確保零 Stack Trace 或內部資料庫錯誤訊息外洩。

&#x20;  - 檢查 Log 記錄（Serilog / ILogger）是否嚴禁印出明文密碼、API Key、Bearer Token、身分證字號或信用卡號，且不使用字串插值寫入 Log 模板。

4\. \*\*密碼學與機密管理合規（Weak Cryptography — CWE-327 / Hardcoded Secrets）\*\*

&#x20;  - 掃描程式碼與組態檔是否殘留硬編碼之 `nvapi-`、`sk-`、私鑰標頭、連線字串明文密碼或內部 IP。

&#x20;  - 確認雜湊與加密一律使用 `SHA-256` / `SHA-512`、`AES-256-GCM` 與 `RandomNumberGenerator`（禁止 `MD5`、`SHA1`、`DES`、`ECB` 或 `System.Random` 產生安全權杖）。

5\. \*\*效能與阻斷服務防禦（DoS \& Resource Exhaustion — CWE-400）\*\*

&#x20;  - 檢查唯讀查詢是否正確使用 `.AsNoTracking()` 並投影為 DTO（防範 N+1 查詢與記憶體膨脹）。

&#x20;  - 檢查分頁查詢是否強制設定 `MaxPageSize` 上限（預設 `≤ 100`），檔案與串流端點是否設定大小與區段數量上限。

6\. \*\*空值安全與編譯器警告防線\*\*

&#x20;  - 檢查是否濫用 Null-forgiving 運算子 `!` 壓制空值警告，或遺漏 `ArgumentNullException.ThrowIfNull`。



\## 階段三：供應鏈套件弱點與零警告編譯稽核（CLI 實測）

在終端機執行以下兩項指令並將實際結果納入報告：

1\. 執行 `dotnet list package --vulnerable --include-transitive` 檢核所有已知 High / Critical CVE 弱點。

2\. 執行 `dotnet build --configuration Release -p:TreatWarningsAsErrors=true --nologo` 確認零警告編譯狀態。



\## 階段四：產出標準《資安審查報告》並自動歸檔（`/sdlc-archive`）

1\. 確認目標 `\[專案名稱]`（例如 `PhysLIMS`；若未指定須先詢問使用者）。

2\. 依照台灣繁體中文用語、表格換行使用 `<br>`、比較符號使用純文字 Unicode（`≤`、`≥`、`≠`、`→`、嚴禁 LaTeX 語法）之排版紅線，產出完整報告。

3\. 將報告寫入 `G:\\我的雲端硬碟\\專案\\\[專案名稱]\\審查文件\\資安審查\\YYYY-MM-DD\_資安審查\_\[審查範圍主題].md`，並於對話中回報\*\*高／中／低風險統計摘要\*\*與\*\*完整 Windows 檔案儲存路徑\*\*。



