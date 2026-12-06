using System.Text.Json;
using System.Text.Json.Serialization;
using SGSFramework.Core.FileManagement;

namespace SGS.Modules.FMS.Infrastructure.Options;

/// <summary>
/// 可於「檔案管理配置」頁維護的設定文件（JSON 存於 fms.FileSettings）。
/// 刻意不含任何機密（S3 AccessKey / SecretKey、Azure ConnectionString）：機密只能由環境變數或 claudesettings.json 注入，
/// 套用時沿用 appsettings 繫結結果中的機密值。
/// </summary>
public sealed class FileSettingsDocument
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        WriteIndented = false
    };

    public string DefaultCategory { get; set; } = FileCategoryOptions.GeneralCategory;

    public long MaxFileSizeBytes { get; set; } = 100L * 1024 * 1024;

    public UploadSettings Upload { get; set; } = new();

    public PurgeSettings Purge { get; set; } = new();

    public WatermarkSettings Watermark { get; set; } = new();

    public ThumbnailSettings ThumbnailCache { get; set; } = new();

    public Dictionary<string, CategorySettings> Categories { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>機密等級政策（四個等級一律完整輸出，缺漏者以內建預設補齊）</summary>
    public Dictionary<FileClassification, ClassificationSettings> Classifications { get; set; } = [];

    public Dictionary<StorageTarget, TargetSettings> Targets { get; set; } = [];

    public sealed class UploadSettings
    {
        public long MaxInMemoryBufferBytes { get; set; } = 50L * 1024 * 1024;
        public int EncryptionChunkSize { get; set; } = 64 * 1024;
    }

    public sealed class PurgeSettings
    {
        public int RetentionDays { get; set; } = 30;
        public int BatchSize { get; set; } = 200;
        public int MaxBatchesPerRun { get; set; } = 50;
    }

    public sealed class WatermarkSettings
    {
        public int Dpi { get; set; } = 120;
        public int MaxPages { get; set; } = 50;
        public int Opacity { get; set; } = 80;
    }

    public sealed class ThumbnailSettings
    {
        public bool Enabled { get; set; } = true;
        public long MaxMemoryBytes { get; set; } = 256L * 1024 * 1024;
        public int SlidingExpirationMinutes { get; set; } = 60;
    }

    public sealed class ClassificationSettings
    {
        public bool Encrypt { get; set; } = true;
        public bool Mask { get; set; }
        public bool Watermark { get; set; }
    }

    public sealed class CategorySettings
    {
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public StorageTarget Target { get; set; } = StorageTarget.LocalPrivate;
        public string? Container { get; set; }
        public string[] AllowedExtensions { get; set; } = [];
        public long? MaxFileSizeBytes { get; set; }
        public bool AllowGenericApi { get; set; } = true;
        public bool Encrypt { get; set; } = true;
        public bool ViewOnly { get; set; }
        public int CacheMaxAgeSeconds { get; set; } = 86400;
        /// <summary>預設機密等級（Public / Internal / Confidential / TopSecret）；null＝依加密設定推導（加密為內部、不加密為公開）</summary>
        public string? DefaultClassification { get; set; }
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public FileClassification MinClassification { get; set; } = FileClassification.Public;
    }

    public sealed class TargetSettings
    {
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public StorageProviderKind Provider { get; set; } = StorageProviderKind.FileSystem;
        public string? RootPath { get; set; }
        public string DefaultContainer { get; set; } = "files";
        public S3Settings S3 { get; set; } = new();
        public AzureSettings AzureBlob { get; set; } = new();
    }

    public sealed class S3Settings
    {
        public string? ServiceUrl { get; set; }
        public string Region { get; set; } = "us-east-1";
        public bool ForcePathStyle { get; set; } = true;
        public bool AutoCreateBucket { get; set; }
        public int PartSizeMb { get; set; } = 8;
    }

    public sealed class AzureSettings
    {
        public bool AutoCreateContainer { get; set; }
    }

    /// <summary>由生效中的組態擷取可編輯欄位</summary>
    public static FileSettingsDocument FromOptions(FileManagementOptions o, IReadOnlySet<string>? moduleOwned = null)
    {
        ArgumentNullException.ThrowIfNull(o);

        return new FileSettingsDocument
        {
            DefaultCategory = o.DefaultCategory,
            MaxFileSizeBytes = o.MaxFileSizeBytes,
            Upload = new UploadSettings { MaxInMemoryBufferBytes = o.Upload.MaxInMemoryBufferBytes, EncryptionChunkSize = o.Upload.EncryptionChunkSize },
            Purge = new PurgeSettings { RetentionDays = o.Purge.RetentionDays, BatchSize = o.Purge.BatchSize, MaxBatchesPerRun = o.Purge.MaxBatchesPerRun },
            Watermark = new WatermarkSettings { Dpi = o.Watermark.Dpi, MaxPages = o.Watermark.MaxPages, Opacity = o.Watermark.Opacity },
            ThumbnailCache = new ThumbnailSettings
            {
                Enabled = o.ThumbnailCache.Enabled,
                MaxMemoryBytes = o.ThumbnailCache.MaxMemoryBytes,
                SlidingExpirationMinutes = o.ThumbnailCache.SlidingExpirationMinutes
            },
            Categories = o.Categories.Where(c => moduleOwned is null || !moduleOwned.Contains(c.Key)).ToDictionary(c => c.Key, c => new CategorySettings
            {
                Target = c.Value.Target,
                Container = c.Value.Container,
                AllowedExtensions = c.Value.AllowedExtensions,
                MaxFileSizeBytes = c.Value.MaxFileSizeBytes,
                AllowGenericApi = c.Value.AllowGenericApi,
                Encrypt = c.Value.Encrypt,
                ViewOnly = c.Value.ViewOnly,
                CacheMaxAgeSeconds = c.Value.CacheMaxAgeSeconds,
                DefaultClassification = c.Value.EffectiveDefaultClassification.ToString(),
                MinClassification = c.Value.MinClassification
            }, StringComparer.OrdinalIgnoreCase),
            Classifications = Enum.GetValues<FileClassification>().ToDictionary(l => l, l =>
            {
                var p = o.PolicyOf(l);
                return new ClassificationSettings { Encrypt = p.Encrypt, Mask = p.Mask, Watermark = p.Watermark };
            }),
            Targets = o.Targets.ToDictionary(t => t.Key, t => new TargetSettings
            {
                Provider = t.Value.Provider,
                RootPath = t.Value.RootPath,
                DefaultContainer = t.Value.DefaultContainer,
                S3 = new S3Settings
                {
                    ServiceUrl = t.Value.S3.ServiceUrl,
                    Region = t.Value.S3.Region,
                    ForcePathStyle = t.Value.S3.ForcePathStyle,
                    AutoCreateBucket = t.Value.S3.AutoCreateBucket,
                    PartSizeMb = t.Value.S3.PartSizeMb
                },
                AzureBlob = new AzureSettings { AutoCreateContainer = t.Value.AzureBlob.AutoCreateContainer }
            })
        };
    }

    /// <summary>
    /// 將文件套用到組態（就地修改）：分類（不含模組擁有者）與儲存目標以文件為準整組取代；儲存目標的機密沿用 <paramref name="o"/> 原有值。
    /// </summary>
    public void ApplyTo(FileManagementOptions o, IReadOnlySet<string>? moduleOwned = null)
    {
        ArgumentNullException.ThrowIfNull(o);

        o.DefaultCategory = DefaultCategory;
        o.MaxFileSizeBytes = MaxFileSizeBytes;
        o.Upload.MaxInMemoryBufferBytes = Upload.MaxInMemoryBufferBytes;
        o.Upload.EncryptionChunkSize = Upload.EncryptionChunkSize;
        o.Purge.RetentionDays = Purge.RetentionDays;
        o.Purge.BatchSize = Purge.BatchSize;
        o.Purge.MaxBatchesPerRun = Purge.MaxBatchesPerRun;
        o.Watermark.Dpi = Watermark.Dpi;
        o.Watermark.MaxPages = Watermark.MaxPages;
        o.Watermark.Opacity = Watermark.Opacity;
        o.ThumbnailCache.Enabled = ThumbnailCache.Enabled;
        o.ThumbnailCache.MaxMemoryBytes = ThumbnailCache.MaxMemoryBytes;
        o.ThumbnailCache.SlidingExpirationMinutes = ThumbnailCache.SlidingExpirationMinutes;

        var categories = new Dictionary<string, FileCategoryOptions>(StringComparer.OrdinalIgnoreCase);
        // 模組擁有的分類不受自訂配置影響：沿用組態原值；文件中即使出現同代碼項目也忽略
        if (moduleOwned is not null)
        {
            foreach (var (code, existing) in o.Categories)
            {
                if (moduleOwned.Contains(code)) categories[code] = existing;
            }
        }

        foreach (var (code, c) in Categories)
        {
            if (moduleOwned?.Contains(code.Trim()) == true) continue;
            categories[code.Trim()] = new FileCategoryOptions
            {
                Target = c.Target,
                Container = string.IsNullOrWhiteSpace(c.Container) ? null : c.Container.Trim(),
                AllowedExtensions = c.AllowedExtensions ?? [],
                MaxFileSizeBytes = c.MaxFileSizeBytes,
                AllowGenericApi = c.AllowGenericApi,
                Encrypt = c.Encrypt,
                ViewOnly = c.ViewOnly,
                CacheMaxAgeSeconds = c.CacheMaxAgeSeconds,
                DefaultClassification = Enum.TryParse<FileClassification>(c.DefaultClassification, ignoreCase: true, out var level) && Enum.IsDefined(level) ? level : null,
                MinClassification = c.MinClassification
            };
        }

        o.Categories = categories;

        // 機密等級政策以文件為準整組取代（文件缺漏的等級改用內建預設）
        var classifications = new Dictionary<FileClassification, ClassificationPolicyOptions>();
        foreach (var level in Enum.GetValues<FileClassification>())
        {
            var p = Classifications.TryGetValue(level, out var configured)
                ? new FileClassificationPolicy(configured.Encrypt, configured.Mask, configured.Watermark)
                : FileClassifications.DefaultPolicy(level);
            classifications[level] = new ClassificationPolicyOptions { Encrypt = p.Encrypt, Mask = p.Mask, Watermark = p.Watermark };
        }

        o.Classifications = classifications;

        var targets = new Dictionary<StorageTarget, StorageTargetOptions>();
        foreach (var (target, t) in Targets)
        {
            targets[target] = BuildTarget(t, o.Targets.GetValueOrDefault(target));
        }

        o.Targets = targets;
    }

    /// <summary>建立儲存目標選項；機密（S3 金鑰、Azure 連線字串）沿用 <paramref name="existing"/>（來自 appsettings / 環境變數）</summary>
    public static StorageTargetOptions BuildTarget(TargetSettings t, StorageTargetOptions? existing) => new()
    {
        Provider = t.Provider,
        RootPath = string.IsNullOrWhiteSpace(t.RootPath) ? null : t.RootPath.Trim(),
        DefaultContainer = t.DefaultContainer,
        S3 = new S3StorageOptions
        {
            ServiceUrl = string.IsNullOrWhiteSpace(t.S3.ServiceUrl) ? null : t.S3.ServiceUrl.Trim(),
            Region = t.S3.Region,
            ForcePathStyle = t.S3.ForcePathStyle,
            AutoCreateBucket = t.S3.AutoCreateBucket,
            PartSizeMb = t.S3.PartSizeMb,
            AccessKey = existing?.S3.AccessKey,
            SecretKey = existing?.S3.SecretKey
        },
        AzureBlob = new AzureBlobStorageOptions
        {
            AutoCreateContainer = t.AzureBlob.AutoCreateContainer,
            ConnectionString = existing?.AzureBlob.ConnectionString
        }
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static FileSettingsDocument? FromJson(string json) => JsonSerializer.Deserialize<FileSettingsDocument>(json, JsonOptions);
}
