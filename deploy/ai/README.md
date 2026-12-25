# AI 閘道與算力排程維運手冊

適用：SGS.Modules.AGW（閘道）、SGS.Modules.AIC（算力排程）。

> **驗證狀態**：路由、備援、溢出、預算與租約已用模擬節點在本機驗證。真實的 MIG、vLLM 批次吞吐量、DCGM 指標與公有雲**尚未驗證**，上線前請在正式環境各測一次。

## 1. 分工

| 元件 | 決定的事 |
| :--- | :--- |
| AGW | 用哪個等級的模型、能不能外送、額度是否足夠、失敗時換誰 |
| AIC | 交給哪個節點、排多久、地端是否滿載 |
| vLLM | 把同時進來的請求合併執行（Continuous Batching） |
| 維運 | 切 MIG／vGPU、啟停容器、訓練作業。應用程式不執行 `nvidia-smi` |

## 2. 上線順序

1. 備份資料庫。
2. 建置並部署整個 `SGSFramework.slnx`（Core 有異動，後端與**所有**外掛要一起更新）。
3. 啟動 API，`agw` 資料表會自動建立。若日誌出現無法授權 `agw` 的警告，請 DBA 執行 `docs/sql/20261224_grant_agw_schema.sql`。
4. 授權角色：

   | 權限 | 用途 |
   | :--- | :--- |
   | `AGW.GATEWAY.READ`、`AGW.USAGE.READ` | 看閘道狀態、用量與預算 |
   | `AGW.BUDGET.MANAGE` | 維護預算、清除快取 |
   | `AGW.TRACE.READ` | 查詢單筆 AI 呼叫與處理步驟 |
   | `AGW.SETTINGS.MANAGE` | 檢視與修改閘道參數 |
   | `AIC.NODE.READ`、`AIC.NODE.MANAGE` | 看節點、停止或恢復派工 |
   | `AIC.COMPUTE.MANAGE` | 解除會議互斥（既有權限） |

5. 授權系統帳號 scope：排程帳號 `agw.usage.purge`；批次作業 runner 帳號 `aic.lease.manage`。
6. 部署前端。
   選單位於「AI 平台領域類」。若環境先前已建立這兩個選單，啟動時不會自動搬移，請在選單管理調整上層或執行「重建選單」。
7. 先只讓 REQ 走閘道，觀察正常後再把 `Meeting:Provider`、`Manual:Provider` 改為 `Gateway`。

**退回**：把 `Meeting:Provider`、`Manual:Provider` 改回原值並重新啟動即可。清空 `AiCompute:Nodes` 會回到單機單槽。

## 3. 登記節點

每個引擎（或每個 MIG 切片）登記為一個節點：

```jsonc
"AiGateway": {
  "Enabled": true,
  // 有登記節點時，地端只需要一個目標；實際位址與模型由節點決定
  "Targets": { "local": { "BaseUrl": "http://gpu01:8001/v1", "Model": "qwen3-14b" } }
},
"AiCompute": {
  "Nodes": {
    "gpu0-a": { "Engine": "Vllm", "BaseUrl": "http://gpu01:8001/v1", "Model": "qwen3-14b", "MaxConcurrency": 16, "MaxContextTokens": 32768, "MigProfile": "3g.40gb", "VramGb": 40 },
    "gpu0-b": { "Engine": "Vllm", "BaseUrl": "http://gpu01:8002/v1", "Model": "qwen3-14b", "MaxConcurrency": 16, "MaxContextTokens": 32768, "Role": "Flex" }
  }
},
"Requirements": { "WorkerCount": 4 },
"Meeting": { "WorkerCount": 2 },
"Manual": { "WorkerCount": 2 }
```

- `Model` 要等於 vLLM 的 `--served-model-name`。
- `MaxConcurrency` 不要大於 `--max-num-seqs`，`MaxContextTokens` 不要大於 `--max-model-len`。
- **`WorkerCount` 預設是 1**。只加節點而不調高它，各模組一次仍只送出一筆，GPU 用不滿。
- 看圖（操作手冊）需要一個 `Tiers` 明確列出 `Vision` 的節點，否則會回報沒有可處理圖片的節點。
- 金鑰只用環境變數，例如 `AiCompute__Nodes__gpu0-a__ApiKey`。
- 位址只接受本機或內網。

## 4. MIG 切分

由維運在主機上執行；會中斷該 GPU 上的所有工作。

```bash
nvidia-smi -i 0 -mig 1          # 啟用 MIG（可能需要重設 GPU）
nvidia-smi mig -i 0 -lgip       # 列出可用設定檔
nvidia-smi mig -i 0 -cgi <設定檔 ID>,<設定檔 ID> -C
nvidia-smi -L                   # 取得 MIG-<UUID>
```

把 UUID 填入 `vllm.env` 的 `MIG_A`、`MIG_B`，再啟動 `docker-compose.vllm.yml`。vGPU 由虛擬化平台配置，對本系統來說同樣是「一個引擎一個節點」。

## 5. 網路與安全

- vLLM 的 `--api-key` 只保護 `/v1` 等推論路徑，**`/metrics`、`/health` 沒有驗證**。防火牆只允許 API 伺服器與監控主機連入。
- 金鑰以命令列參數傳給容器，主機上能執行 `docker inspect` 的人都看得到；請限制 Docker 群組成員。
- 不要在正式環境啟用 vLLM 的睡眠模式：它需要開發模式端點，官方說明不可用於正式環境。離峰讓出 GPU 請直接停止容器。

## 6. 潮汐：離峰把節點租給批次作業

```jsonc
"Tidal": {
  "OffPeak": [ { "Days": "Workday", "Start": "20:00", "End": "07:00" }, { "Days": "Holiday", "Start": "00:00", "End": "00:00" } ],
  "YieldLeadMinutes": 30
}
```

時間是台灣時間，假日取自行事曆模組。只有 `Flex`（離峰時）與 `Batch` 節點可以出租。

Runner 以系統帳號（scope `aic.lease.manage`）依序執行：

1. `POST /api/v1/ai-compute/batch-leases`，內容 `{"nodeName":"gpu0-b","purpose":"夜間微調","kind":"Training","wait":true}`。`kind` 為 `Training` 或 `Batch`（預設），只影響儀表板分類。`wait` 省略或為 `false` 時，沒有可出租的節點會回 409；為 `true` 則改為排隊，先到先得，最多 100 筆。
2. 每 60 秒 `PUT /api/v1/ai-compute/batch-leases/{id}/heartbeat`，看回覆的 `phase`：
   - `Queued`：仍在排隊，尚未取得節點，**不要動 GPU**，繼續送心跳。
   - `Draining`：還有推論在執行，**先不要動 GPU**。
   - `Active`：停止該 vLLM 容器，開始批次作業。
   - `Yielding`：存檔並結束作業。
   - 404：租約已失效，立刻停止作業。
3. 結束後啟動 vLLM 容器，再 `DELETE /api/v1/ai-compute/batch-leases/{id}`。節點通過健康檢查後才會重新接推論。

超過 180 秒沒有心跳，系統會收回租約。租約只存在記憶體，API 重新啟動後 runner 會收到 404。

## 7. 公有雲溢出（預設關閉）

以下條件**全部**符合才會外送：

1. `AiGateway:Cloud:Enabled=true`，主機列在 `AllowedHosts` 且為 HTTPS。
2. `AiGateway:MaskPii=true`。
3. `Governance:CloudMonthlyCostLimit` 大於 0 且本月未超過；雲端目標要填單價，否則成本會算成 0。
4. 該工作類型在 `AiGateway:Workloads` 明確放寬為 `Internal` 或 `Public`。REQ、MTG、MAN 預設都是 `Confidential`，不會外送。
5. 內容沒有圖片，也沒有命中提示注入防護。

另外要設定 `AiGateway:Routing:Strategy=LocalFirst`。若希望地端**滿載**時也溢出（而不只是故障時），再設定 `AiCompute:Placement:Strategy=LocalFirstBurst`。

遮罩只處理身分證、信用卡、手機、Email、金鑰與連線字串，**不會遮姓名、公司名稱與專案內容**。放寬前請先確認該類文件可以離開公司。

工作類型：`req.extraction`、`req.diagram`、`mtg.minutes`、`man.manual` 等，實際名稱以用量頁「依工作類型」為準。

## 8. 日常查看與排除

| 現象 | 處理 |
| :--- | :--- |
| 節點「不可用」 | 連續 3 次探測失敗（約 30 秒）就停止派工，恢復後自動接回。這段期間的請求會改派其他節點 |
| 要維護某節點 | 算力頁按「停止派工」，等執行中歸零再停容器。重新啟動 API 後此設定會清除 |
| 使用者看到額度已達上限 | 閘道頁調整預算，最多 1 分鐘後生效 |
| 目標狀態為「已斷路」 | 連續失敗觸發斷路，60 秒後自動再試 |
| 用量「未歸屬」 | 該呼叫沒有實驗室或專案，例如全域管理員操作 |

**限制**：多個 API 執行個體各自排隊、各自計算額度，因此額度是近似值，每分鐘以資料庫校正一次。同一 GPU 請避免由多個 API 站台各自占滿 `MaxConcurrency`。

## 9. 成效統計、追蹤與參數配置

AI 閘道頁分為「總覽、快取、錯誤與備援、護欄與追蹤、參數配置」。

- **統計起始日**：升級前的紀錄沒有處理步驟，不列入快取、錯誤與護欄統計，畫面會標示起始日。
- **快取命中率**：分母只含可快取的請求。REQ、MTG、MAN 刻意不用快取，因此目前會顯示沒有可快取的請求。
- **追蹤步驟**（`agw.TraceSteps`）：只存名稱、類別、數量與耗時，不存提示詞、回應或工具參數。預設保留 30 天，與用量紀錄由同一個每日作業清除。
- **工具呼叫**：呼叫端在 `ChatOptions.Tools` 放入工具（MCP C# SDK 的工具也適用），閘道會執行並自動追蹤；工具回傳的內容同樣經過提示防護與個資遮罩。單一請求最多來回 10 次。目前尚無模組使用。
- **參數配置**：路由、斷路、提示防護、快取與保留天數可在畫面修改，存於 `agw.GatewaySettings`，優先於設定檔；與設定檔相同的值不會寫入覆寫。資料不合法時整組忽略並沿用設定檔，日誌會記錄錯誤。異動寫入資料異動稽核，敏感詞加密儲存。
- **只能由設定檔或環境變數修改**：雲端開關、白名單、雲端成本上限、模型位址、個資遮罩與 API Key。

## 10. 硬體監控（算力頁「硬體」分頁）

應用程式只讀 exporter 的指標，不執行 `nvidia-smi`，也不會因為過熱自動停止派工。

1. 在每台 GPU 主機以 `docker-compose.metrics.yml` 啟動 DCGM exporter 與 node_exporter，並掛載 `dcgm-counters.csv`。**風扇、功耗上限、降頻溫度與過熱降頻時間在 exporter 預設清單中是關閉的**，沒有掛載就會顯示「未提供」。
2. exporter 沒有身分驗證，防火牆只允許 API 伺服器連入。
3. 在 `AiCompute:Hosts` 登記主機：

```jsonc
"Hosts": {
  "gpu01": { "DcgmMetricsUrl": "http://gpu01:9400/metrics", "NodeExporterMetricsUrl": "http://gpu01:9100/metrics", "Rack": "A1" }
}
```

節點的 `DcgmMetricsUrl` 與主機相同時，會標示在該主機的 GPU 上；一個節點使用多張 GPU 時，`DcgmGpu` 以逗號分隔。

**指標名稱**：新版 exporter 的名稱帶單位，程式新舊都認得，但清單檔只能寫該版本認得的名稱。使用舊版時請改寫 `dcgm-counters.csv`：

| 項目 | 新版 | 舊版 |
| :--- | :--- | :--- |
| 使用率 | `DCGM_FI_DEV_GPU_UTIL_RATIO` | `DCGM_FI_DEV_GPU_UTIL` |
| MIG 切片使用率 | `DCGM_FI_PROF_GR_ENGINE_UTIL_RATIO` | `DCGM_FI_PROF_GR_ENGINE_ACTIVE` |
| VRAM | `DCGM_FI_DEV_FB_USED_BYTES`、`_FREE_BYTES`、`_RESERVED_BYTES`、`_CAPACITY_BYTES` | `DCGM_FI_DEV_FB_USED`、`_FREE`、`_RESERVED`（容量由三者加總） |
| 溫度 | `DCGM_FI_DEV_GPU_TEMP_CELSIUS`、`DCGM_FI_DEV_MEMORY_TEMP_CELSIUS` | `DCGM_FI_DEV_GPU_TEMP`、`DCGM_FI_DEV_MEMORY_TEMP` |
| 降頻溫度 | `DCGM_FI_DEV_GPU_TEMP_SLOWDOWN_CELSIUS` | `DCGM_FI_DEV_SLOWDOWN_TEMP` |
| 風扇 | `DCGM_FI_DEV_FAN_SPEED_RATIO` | `DCGM_FI_DEV_FAN_SPEED` |
| 功耗、上限 | `DCGM_FI_DEV_BOARD_POWER_WATTS`、`DCGM_FI_DEV_BOARD_POWER_LIMIT_ENFORCED_WATTS` | `DCGM_FI_DEV_POWER_USAGE`、`DCGM_FI_DEV_ENFORCED_POWER_LIMIT` |
| 過熱降頻時間 | `DCGM_FI_DEV_GPU_THERMAL_THROTTLE_SECONDS_TOTAL` | `DCGM_FI_DEV_THERMAL_VIOLATION` |
| NVLink | `DCGM_FI_DEV_NVLINK_THROUGHPUT_BYTES_PER_SECOND` | 不支援，顯示「未提供」（舊版欄位的單位沒有明確文件） |

### Windows 主機（Intel Arc 等非 NVIDIA GPU）

DCGM exporter 只支援 Linux 與 NVIDIA。Windows 主機改用 `windows_exporter`，GPU 收集器預設關閉，安裝時要指定。以系統管理員身分開啟 PowerShell：

```powershell
msiexec /i windows_exporter-<版本>-amd64.msi --% ENABLED_COLLECTORS=gpu LISTEN_ADDR=127.0.0.1 LISTEN_PORT=9182
```

安裝檔以專案自簽憑證簽署，Windows 會顯示「未知的發行者」。安裝前請核對發行頁 `sha256sums.txt` 的雜湊值，不需要把該憑證加入信任清單。

`LISTEN_ADDR=127.0.0.1` 只允許本機讀取，適用於 API 與 GPU 在同一台主機。API 在另一台時改為內網位址，並以防火牆限制只有 API 伺服器能連入，因為它沒有身分驗證。

```jsonc
"Hosts": { "dev01": { "WindowsExporterMetricsUrl": "http://localhost:9182/metrics" } }
```

同一台主機的 `WindowsExporterMetricsUrl` 與 `DcgmMetricsUrl` 只能擇一。

- **使用率**：取最忙碌的引擎（與工作管理員相同），由兩次取樣相減，所以 API 啟動後要等第二次取樣才有數字。單一程序的忙碌時間超過經過時間時視為驅動程式回報錯誤，捨棄該筆（實測 Intel 影像解碼引擎會出現約 800%）。
- **記憶體**：內建顯示晶片使用系統記憶體，畫面標示「與系統共用」，上限由 Windows 決定。
- **溫度、風扇**：驅動程式有回報才會顯示；**功耗**這個來源沒有。沒有溫度就不做過熱示警。
- **NPU**：只有神經網路引擎的裝置不列入。
- 推論節點（`Nodes`）不讀這個來源，閒置率仍只看任務。

**判讀**

- **溫度狀態**：距離降頻溫度 10°C 以內為「接近降頻」，達到或剛發生過熱降頻為「過熱」；兩者都會讓健康檢查 `ai-hardware` 變成 Degraded。沒有降頻溫度就不判斷，可在主機加 `SlowdownTemperatureC`。
- **風扇**：水冷或由機箱散熱的 GPU 沒有風扇讀數，顯示「未提供」屬正常。
- **機櫃功耗**：只是 GPU 功耗合計，不含 CPU、風扇與電源損耗，整櫃用電請看 PDU。指標中斷的主機不計入，畫面會註明。
- **閒置率**：節點可用、沒有任務，且 GPU 使用率低於 5%。沒有 GPU 指標時只看任務，畫面會標示。
- **趨勢**：保留 24 小時，只存在記憶體，API 重新啟動後重新累積；多個 API 執行個體各自統計。需要長期保存請另以 Prometheus 收集。

## 11. 參考

- vLLM：docs.vllm.ai（serve 參數、Docker 部署、Metrics）
- NVIDIA：docs.nvidia.com（MIG User Guide、Container Toolkit CDI）
- DCGM exporter：github.com/NVIDIA/dcgm-exporter；node_exporter：github.com/prometheus/node_exporter；windows_exporter：github.com/prometheus-community/windows_exporter
