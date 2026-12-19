---
name: code-review
description: "執行企業級 .NET 與 C# 程式碼架構、設計模式與效能深度審查，檢核 Clean Architecture 分層、SOLID 原則、EF Core 查詢效能與非同步安全，並自動產出標準程式碼審查報告歸檔至 Google 雲端硬碟。"
---

# 企業級 .NET 程式碼架構與效能審查技能 (`/code-review`)

當使用者要求「執行程式碼審查」、「架構與效能檢核」、「Code Review」或呼叫 `/code-review` 時，必須嚴格依照以下 4 個階段執行，嚴禁跳過任何檢核維度：

## 階段一：確定審查範圍（Git 變更差異或指定模組）
1. 若使用者未指定特定檔案，優先透過 `git diff` / `git status` 鎖定目前分支修改的 `.cs`、`.csproj` 檔案；若指定特定模組（如 `SGS.Modules.FMS`），則完整掃描該模組之各分層檔案。
2. 列出本次審查涵蓋之檔案清單與架構層級歸屬（`Domain` / `Application` / `Infrastructure` / `Presentation`）。

## 階段二：五大架構與效能深度審查維度
針對範圍內程式碼，逐一檢核以下 5 大維度並標註精準的**檔案相對路徑、行號與重構建議**：

1. **Clean Architecture 分層與依賴反轉（DIP / ISP）**
   - 確認依賴方向嚴格單向向內（`Presentation` → `Infrastructure` → `Application` → `Domain`），`Domain` 層零外部基礎設施相依。
   - 檢查 `Controller` 與 Minimal API Endpoint 是否保持薄型（Thin Controller），嚴禁在表現層撰寫商業邏輯、直接操作 `DbContext` 或對外暴露 `Domain` 實體。
   - 檢查介面設計是否符合介面隔離原則（ISP），避免出現超過 7 個方法的肥大介面（Fat Interface），並確認 `Infrastructure` 具體實作優先宣告為 `internal sealed`。
2. **設計模式選型與程式碼異味（Code Smells & OCP）**
   - 檢查是否存在針對租戶、狀態、文件類型或供應商的長串 `if-else` / `switch` 硬編碼分支（違反開閉原則 OCP）；評估是否應重構為 **Strategy Pattern + Keyed DI** 或 **Factory Pattern**。
   - 檢查單一類別是否超過 300 行或單一方法超過 40 行（職責過重，違反單一職責原則 SRP），以及是否存在建構式參數超過 5 個（依賴膨脹）或 Service Locator 反模式（直接注入 `IServiceProvider.GetRequiredService`）。
3. **EF Core 與資料庫存取效能（N+1 查詢與記憶體膨脹）**
   - 確認所有唯讀查詢（Query / GET 端點）皆強制加上 `.AsNoTracking()`（或 `.AsNoTrackingWithIdentityResolution()`），避免 ChangeTracker 追蹤大量實體消耗記憶體。
   - 檢查是否存在迴圈內觸發資料庫查詢之 **N+1 問題**，以及是否遺漏 `.Select(...)` 投影而直接將整張資料表欄位撈回記憶體。
   - 檢查分頁查詢是否先執行 `.Skip().Take()` 再 `.ToListAsync()`（嚴禁先 `.ToListAsync()` 撈全表再在記憶體分頁），並限制 `MaxPageSize ≤ 100`。
4. **非同步程式設計與資源生命週期（Async/Await & Concurrency）**
   - 嚴禁使用 `.Result`、`.Wait()` 或 `.GetAwaiter().GetResult()`（防止 ThreadPool 死結與執行緒耗盡）。
   - 確認所有非同步 I/O 方法簽章皆接受 `CancellationToken ct = default` 並完整向下傳遞至 EF Core、HttpClient 與檔案串流操作。
   - 檢查 `IDisposable` / `IAsyncDisposable` 資源（如 `Stream`、`HttpResponseMessage`、`DbContext`）是否正確使用 `using` / `await using` 釋放，且無在迴圈內 `new HttpClient()`（Socket 耗盡風險）。
5. **C# 14 現代化語法與空值邊界防禦**
   - 確認無濫用 `!`（Null-forgiving operator）壓制編譯器警告，優先使用 `is null`、`is not null` 與 `ArgumentNullException.ThrowIfNull`。
   - 檢查時間處理一律使用 `DateTimeOffset.UtcNow` 或注入 `TimeProvider`（方便單元測試抽換時間），禁止散落本機時區相依的 `DateTime.Now`。

## 階段三：編譯與測試驗證
在終端機執行 `dotnet build --configuration Release -p:TreatWarningsAsErrors=true --nologo` 確認零警告編譯通過，並檢視相關單元測試覆蓋情形。

## 階段四：產出標準《程式碼審查報告》並自動歸檔（`/sdlc-archive`）
1. 確認目標 `[專案名稱]`（例如 `PhysLIMS`；若未指定須先詢問使用者）。
2. 依照台灣繁體中文用語、表格儲存格換行使用 `<br>`、比較符號使用純文字 Unicode（`≤`、`≥`、`≠`、`→`、嚴禁 LaTeX 語法）之排版紅線，產出完整報告（含「架構／效能問題清單」、「重構前後程式碼對比範例」與「優先重構建議」）。
3. 將報告寫入 `G:\我的雲端硬碟\專案\[專案名稱]\審查文件\程式碼審查\YYYY-MM-DD_程式碼審查_[審查範圍主題].md`，並回報**完整 Windows 檔案儲存路徑**。