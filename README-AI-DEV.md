# 🚀 PhysLIMS 團隊 AI 輔助開發快速上手指南 (`README-AI-DEV.md`)

歡迎加入 **PhysLIMS (`SGSFramework`)** 開發團隊！本專案導入「**雲端免費大模型 ＋ 本機全離線模型 ＋ 雙代理架構治理**」標準開發流，請依照以下 4 個步驟完成本機環境設定，5 分鐘即可開始高效率開發。

---

## 第一步：認識專案唯一規範 (`CLAUDE.md`)

* 本儲存庫根目錄的 **`CLAUDE.md`** 為所有 AI 工具（Claude Code、Google Antigravity、VS 2026 Copilot）的**唯一事實來源（Single Source of Truth）**。
* **核心紅線速記**：
  1. 一律使用**台灣繁體中文**撰寫文件、註解與 Commit 訊息（禁用簡體字與大陸用語）。
  2. 所有新增/修改程式碼必須通過零警告編譯（`-p:TreatWarningsAsErrors=true`）。
  3. **嚴禁將任何 API Key、密碼或連線字串寫入程式碼或設定檔**。

---

## 第二步：設定 Visual Studio 2026 混合 AI 引擎

請開啟 VS 2026 → **AI 自訂 > 語言模型**，依需求掛載以下兩組免費端點（兩者搭配使用，零額外花費）：

### 1. 雲端主力引擎（免費 NVIDIA NIM — 處理一般重推理、跨檔修改與看截圖）
1. 前往 [NVIDIA Build 平台](https://nvidia.com) 免費註冊並取得 `nvapi-` 開頭金鑰。
2. 在 VS 2026 新增 **Custom Endpoint**：
   * **端點 URL**：`https://nvidia.com`
   * **API 金鑰**：貼上您的 `nvapi-...` 金鑰
   * **推薦啟用模型**：`qwen/qwen4-35b-a3b`（勾選 **工具呼叫、視覺**）。

### 2. 本機離線引擎（Ollama — 處理高機密核心業務邏輯，資料 100% 不出電腦）
1. 安裝並啟動 [Ollama](https://ollama.com)，於終端機執行 `ollama pull qwen2.5:14b`（若需離線看截圖可加裝 `ollama pull qwen3-vl:8b-instruct`）。
2. 在 VS 2026 新增 **Custom Endpoint**：
   * **端點 URL**：`http://localhost:11434/v1`
   * **API 金鑰**：填入 `ollama`（佔位字串即可）
   * **參數調整**：將內容大小（Context）設為 **`32768`**；`qwen2.5:14b` **取消勾選視覺**，`qwen3-vl:8b-instruct` **勾選視覺**。

---

## 第三步：日常開發黃金操作守則（避坑必看）

| 任務類型 | 選用模型與模式 | 正確操作方式 |
| :--- | :--- | :--- |
| **一般功能開發 / 看錯誤截圖** | 雲端 `qwen/qwen4-35b-a3b`<br>（**`+ Agent` 模式**） | 可直接請 AI 跨檔案修改程式碼或貼上錯誤截圖排錯。 |
| **高機密核心邏輯審查** | 本機 `qwen2.5:14b`<br>（**`Ask` 詢問模式**） | **禁止開 `Agent` 模式**！請用滑鼠**反白選取目標程式碼後按 `Alt + /`** 提問，避免同名檔案抓錯。 |
| **跨模組大重構 / 全專案掃描** | **Claude Code** / **Antigravity** | 涉及 `≥ 3` 個檔案變更前，要求代理先產出執行計畫（Implementation Plan）確認後再動工。 |
| **執行 `git commit` 提交** | 雲端 `qwen/qwen4-35b-a3b`<br>（**必須先按 `+` 開新聊天**） | 切換至 Commit 任務前，**務必先點右上角 `+` 開新對話**清空歷史，避免觸發雲端 `422` 安全過濾器誤判。 |

---

## 第四步：啟用本機 Git Pre-commit 安全門檻

為確保每次提交皆符合團隊零警告與資安規範，請確認 `.git/hooks/pre-commit` 已啟用（可向團隊 Tech Lead 取得 `Install-PreCommitHook.ps1` 執行安裝）。每次執行 `git commit` 時會自動把關：
1. **敏感字元掃描**：自動攔截誤加入暫存區的 `nvapi-`、`sk-`、私鑰與明文資料庫密碼。
2. **零警告編譯檢核**：自動執行 `dotnet build SGSFramework.slnx --configuration Release -p:TreatWarningsAsErrors=true`，有任何警告即阻斷提交。

---

> 📖 **完整架構與治理細節**：請參閱 Google 雲端硬碟之《全套 AI 開發環境與雙代理治理 SOP 操作手冊》（`G:\我的雲端硬碟\專案\PhysLIMS\規格文件\`）。
