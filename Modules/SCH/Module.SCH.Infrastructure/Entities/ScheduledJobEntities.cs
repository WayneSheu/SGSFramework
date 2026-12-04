using SGSFramework.Core.Abstractions.Statuses;
using System.Text.Json.Serialization;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using SGSFramework.Core.Abstractions.Entities.AuditLogs;
using System;
using System.ComponentModel;

namespace SGS.Modules.SCH.Infrastructure.Entities
{
    /// <summary>
    /// 排程作業的執行期設定：由排程管理頁暫停 / 啟動，重啟後仍維持（組態 Scheduler:Jobs 決定作業是否存在，此表決定是否自動排程）。
    /// </summary>
    [DisplayName("排程作業設定")]
    [Comment("排程作業的執行期設定：由排程管理頁暫停 / 啟動，系統重啟後仍維持")]
    public class ScheduledJobSetting : IAuditable
    {
        [DisplayName("作業識別碼")]
        [Comment("週期作業 ID（例如 database-backup-full）")]
        public string JobId { get; set; } = string.Empty;

        [DisplayName("是否暫停")]
        [Comment("是否暫停自動排程（暫停時仍可手動立即執行）")]
        public bool IsPaused { get; set; }

        [DisplayName("暫停原因")]
        [Comment("暫停原因")]
        public string? PauseReason { get; set; }

        [DisplayName("自訂週期")]
        [Comment("排程管理頁設定的 Cron（5 碼）；null 表示沿用組態 / 程式預設")]
        public string? Cron { get; set; }

        [DisplayName("自訂時區")]
        [Comment("排程管理頁設定的時區（IANA 或 Windows ID）；null 表示沿用組態預設")]
        public string? TimeZone { get; set; }

        [DisplayName("建立人員")]
        [Comment("建立人員")]
        public string CreatedBy { get; set; } = string.Empty;

        [DisplayName("建立時間")]
        [Comment("建立時間")]
        public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

        [DisplayName("最後異動人員")]
        [Comment("最後暫停 / 啟動的人員")]
        public string? UpdatedBy { get; set; }

        [DisplayName("最後異動時間")]
        [Comment("最後暫停 / 啟動的時間")]
        public DateTimeOffset? UpdatedAtUtc { get; set; }
    }

    /// <summary>
    /// 排程作業執行紀錄：每次嘗試一筆（重試為新的一筆），保留 Hangfire 作業 ID 供追查。
    /// </summary>
    [DisplayName("排程作業執行紀錄")]
    [Comment("排程作業執行紀錄：每次嘗試一筆（重試為新的一筆）")]
    public class ScheduledJobRun
    {
        [DisplayName("識別主鍵")]
        [Comment("識別主鍵")]
        public Guid Id { get; set; } = Guid.NewGuid();

        [DisplayName("作業識別碼")]
        [Comment("週期作業 ID（例如 database-backup-full）")]
        public string JobId { get; set; } = string.Empty;

        [DisplayName("作業名稱")]
        [Comment("執行當下的作業顯示名稱")]
        public string JobName { get; set; } = string.Empty;

        [DisplayName("Hangfire 作業 ID")]
        [Comment("Hangfire 背景作業 ID（同一作業的重試共用）")]
        public string HangfireJobId { get; set; } = string.Empty;

        [DisplayName("嘗試次數")]
        [Comment("第幾次嘗試（1 = 首次執行）")]
        public int Attempt { get; set; } = 1;

        [DisplayName("觸發方式")]
        [Comment("觸發方式：Schedule（排程）或 Manual（手動立即執行）")]
        public string Trigger { get; set; } = ScheduledJobTriggers.Schedule;

        [DisplayName("觸發人員")]
        [Comment("手動執行的人員帳號；排程觸發為 null")]
        public string? TriggeredBy { get; set; }

        [DisplayName("執行狀態")]
        [Comment("執行狀態：Running / Succeeded / Failed / Retrying")]
        public ScheduledJobRunStatus Status { get; set; } = ScheduledJobRunStatus.Running;

        [DisplayName("開始時間")]
        [Comment("開始時間")]
        public DateTimeOffset StartedAt { get; set; }

        [DisplayName("結束時間")]
        [Comment("結束時間")]
        public DateTimeOffset? FinishedAt { get; set; }

        [DisplayName("耗時（毫秒）")]
        [Comment("耗時（毫秒）")]
        public long? DurationMs { get; set; }

        [DisplayName("訊息")]
        [Comment("失敗原因或重試說明")]
        public string? Message { get; set; }

        [DisplayName("執行節點")]
        [Comment("執行作業的伺服器（多節點時追查用）")]
        public string? ServerName { get; set; }
    }

    public static class ScheduledJobTriggers
    {
        public const string Schedule = "Schedule";
        public const string Manual = "Manual";
    }

    /// <summary>排程執行狀態（API 以成員名稱字串傳遞；資料庫以同名字串儲存）</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [StatusEnum("sch.jobRun", "排程執行狀態", Description = "每次嘗試一筆；失敗但會重試者為 Retrying，最終失敗為 Failed。")]
    public enum ScheduledJobRunStatus
    {
        [Display(Name = "執行中")]
        [StatusTone(StatusTones.Info)]
        Running = 1,

        [Display(Name = "成功")]
        [StatusTone(StatusTones.Success)]
        Succeeded = 2,

        [Display(Name = "失敗")]
        [StatusTone(StatusTones.Danger)]
        Failed = 3,

        /// <summary>本次嘗試失敗，已排定重試</summary>
        [Display(Name = "等待重試", Description = "本次嘗試失敗，已排定重試。")]
        [StatusTone(StatusTones.Warning)]
        Retrying = 4
    }

}
