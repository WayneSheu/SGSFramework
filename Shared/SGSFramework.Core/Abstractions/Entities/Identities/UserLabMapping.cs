// 檔案路徑：src/SGSFramework.Core/Entities/Identities/UserLabMapping.cs

#nullable enable
namespace SGSFramework.Core.Abstractions.Entities.Identities;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SGSFramework.Core.Abstractions.Entities.AuditLogs;
using System;
using System.ComponentModel;

/// <summary>
/// UserLabMapping 用於管理用戶與實驗室之間的關聯，包括用戶的主要實驗室和職位標題等信息。
/// </summary>
[DisplayName("用戶與實驗室映射")]
[Comment("用戶與實驗室映射（管理用戶與實驗室之間的關聯，包括用戶的主要實驗室和職位標題等信息）")]
public class UserLabMapping : IAuditable
{

    private static readonly TimeZoneInfo TaiwanTimeZone = TimeZoneInfo.FindSystemTimeZoneById(
        OperatingSystem.IsWindows() ? "Taipei Standard Time" : "Asia/Taipei");

    [DisplayName("使用者識別鍵")]
    [Comment("使用者識別鍵")]     
    public Guid UserId { get; private set; }
    
    [DisplayName("實驗室識別鍵")]
    [Comment("實驗室識別鍵")]
    public int LabId { get; private set; }
   
    [DisplayName("區域實驗室識別鍵")]
    [Comment("區域實驗室識別鍵")]
    public Guid TenantLabId { get; private set; }
    
    [DisplayName("歸屬類別")]
    [Comment("歸屬類別：0=主要、1=兼任、2=支援")]
    public LabAssignmentType AssignmentType { get; private set; }

    /// <summary>
    /// 是否為主要實驗室。由 AssignmentType 衍生（資料庫為計算欄位，唯讀），
    /// 變更請透過 AssignmentType / 領域方法。
    /// </summary>
    [DisplayName("是否為主要實驗室")]
    [Comment("是否為主要實驗室（由 AssignmentType 計算，唯讀）")]
    public bool IsPrimary { get; private set; }

    private void SetType(LabAssignmentType type)
    {
        AssignmentType = type;
        IsPrimary = type == LabAssignmentType.Primary;
    }
    
    [DisplayName("職位標題")]
    [Comment("職位標題")]
    public string? JobTitle { get; private set; }
    
    [DisplayName("生效日期")]
    [Comment("生效日期")]   
    public DateTimeOffset EffectiveDate { get; private set; }
   
    [DisplayName("失效日期")]
    [Comment("失效日期")]   
    public DateTimeOffset? ExpiryDate { get; private set; }
    
    [DisplayName("是否啟用")]
    [Comment("是否啟用")]
    public bool IsActive { get; private set; }

    // --- IAuditable 實作 ---
    [DisplayName("建立時間")]
    [Comment("建立時間")]
    public DateTimeOffset CreatedAtUtc { get; set; }

    [DisplayName("建立人員識別鍵")]
    [Comment("建立人員識別鍵")]    
    // CreatedBy 欄位允許 NULL（舊資料無建立者）；IAuditable 宣告為非 Null，為避免變動 EF 欄位而局部抑制 CS8766
#pragma warning disable CS8766
    public string? CreatedBy { get; set; }
#pragma warning restore CS8766

    [DisplayName("最後更新時間")]
    [Comment("最後更新時間")]
    public DateTimeOffset? UpdatedAtUtc { get; set; }

    [DisplayName("最後更新人員識別鍵")]
    [Comment("最後更新人員識別鍵")]
    public string? UpdatedBy { get; set; }

    public virtual ApplicationUser User { get; set; } = null!;

    private UserLabMapping() { }

    /// <summary>
    /// 通用建立處理工廠 (由 IsPrimary 參數決定升降級)
    /// </summary>
    public static UserLabMapping Create(
        Guid userId,
        int labId,
        Guid tenantLabId,
        bool isPrimary,
        string? jobTitle = null,
        DateTimeOffset? effectiveDate = null,
        DateTimeOffset? expiryDate = null,
        string? operatorId = null)
        => Create(userId, labId, tenantLabId,
            isPrimary ? LabAssignmentType.Primary : LabAssignmentType.Secondary,
            jobTitle, effectiveDate, expiryDate, operatorId);

    /// <summary>
    /// 以歸屬類別建立（支援類別須設定失效日）
    /// </summary>
    public static UserLabMapping Create(
        Guid userId,
        int labId,
        Guid tenantLabId,
        LabAssignmentType assignmentType,
        string? jobTitle = null,
        DateTimeOffset? effectiveDate = null,
        DateTimeOffset? expiryDate = null,
        string? operatorId = null)
    {
        var resolvedEffectiveDate = effectiveDate.HasValue
            ? TimeZoneInfo.ConvertTime(effectiveDate.Value, TaiwanTimeZone)
            : GetCurrentTaiwanDateTimeOffset();

        DateTimeOffset? resolvedExpiryDate = expiryDate.HasValue
            ? TimeZoneInfo.ConvertTime(expiryDate.Value, TaiwanTimeZone)
            : null;

        ValidateInputs(userId, labId, tenantLabId, resolvedEffectiveDate, resolvedExpiryDate);
        ValidateSupportPeriod(assignmentType, resolvedExpiryDate);

        var nowUtc = DateTimeOffset.UtcNow;
        var created = new UserLabMapping
        {
            UserId = userId,
            LabId = labId,
            TenantLabId = tenantLabId,
            JobTitle = jobTitle?.Trim(),
            EffectiveDate = resolvedEffectiveDate,
            ExpiryDate = resolvedExpiryDate,
            IsActive = true,
            CreatedAtUtc = nowUtc,
            CreatedBy = operatorId
        };
        created.SetType(assignmentType);
        return created;
    }

    /// <summary>
    /// 創建支援用戶實驗室關聯（須有失效日）
    /// </summary>
    public static UserLabMapping CreateSupport(
        Guid userId,
        int labId,
        Guid tenantLabId,
        DateTimeOffset expiryDate,
        string? jobTitle = null,
        DateTimeOffset? effectiveDate = null,
        string? operatorId = null)
        => Create(userId, labId, tenantLabId, LabAssignmentType.Support, jobTitle, effectiveDate, expiryDate, operatorId);

    /// <summary>
    /// 創建主要用戶實驗室關聯
    /// </summary>
    public static UserLabMapping CreatePrimary(
        Guid userId,
        int labId,
        Guid tenantLabId,
        string? jobTitle = null,
        DateTimeOffset? effectiveDate = null,
        DateTimeOffset? expiryDate = null,
        string? operatorId = null)
    {
        return Create(userId, labId, tenantLabId, isPrimary: true, jobTitle: jobTitle, effectiveDate: effectiveDate, expiryDate: expiryDate, operatorId: operatorId);
    }

    /// <summary>
    /// 創建次要用戶實驗室關聯
    /// </summary>
    public static UserLabMapping CreateSecondary(
        Guid userId,
        int labId,
        Guid tenantLabId,
        string? jobTitle = null,
        DateTimeOffset? effectiveDate = null,
        DateTimeOffset? expiryDate = null,
        string? operatorId = null)
    {
        return Create(userId, labId, tenantLabId, isPrimary: false, jobTitle: jobTitle, effectiveDate: effectiveDate, expiryDate: expiryDate, operatorId: operatorId);
    }

    /// <summary>
    /// 更新詳細屬性內容 (領域領域邏輯)
    /// </summary>
    public void UpdateDetails(
        Guid tenantLabId,
        bool isPrimary,
        string? jobTitle,
        DateTimeOffset effectiveDate,
        DateTimeOffset? expiryDate,
        string? operatorId = null)
        => UpdateDetails(tenantLabId,
            isPrimary ? LabAssignmentType.Primary : LabAssignmentType.Secondary,
            jobTitle, effectiveDate, expiryDate, operatorId);

    public void UpdateDetails(
        Guid tenantLabId,
        LabAssignmentType assignmentType,
        string? jobTitle,
        DateTimeOffset effectiveDate,
        DateTimeOffset? expiryDate,
        string? operatorId = null)
    {
        if (tenantLabId == Guid.Empty) throw new ArgumentException("TenantLabId 不能為 Empty Guid。", nameof(tenantLabId));

        var resolvedEffectiveDate = TimeZoneInfo.ConvertTime(effectiveDate, TaiwanTimeZone);
        DateTimeOffset? resolvedExpiryDate = expiryDate.HasValue
            ? TimeZoneInfo.ConvertTime(expiryDate.Value, TaiwanTimeZone)
            : null;

        if (resolvedExpiryDate.HasValue && resolvedEffectiveDate > resolvedExpiryDate.Value)
            throw new ArgumentException("生效起始日不得大於生效結束日。");
        ValidateSupportPeriod(assignmentType, resolvedExpiryDate);

        TenantLabId = tenantLabId;
        SetType(assignmentType);
        JobTitle = jobTitle?.Trim();
        EffectiveDate = resolvedEffectiveDate;
        ExpiryDate = resolvedExpiryDate;
        IsActive = true;

        SetUpdated(operatorId);
    }

    public void DemoteToSecondary(string? operatorId = null)
    {
        SetType(LabAssignmentType.Secondary);
        SetUpdated(operatorId);
    }

    public void PromoteToPrimary(string? operatorId = null)
    {
        SetType(LabAssignmentType.Primary);
        SetUpdated(operatorId);
    }

    public void Deactivate(string? operatorId = null)
    {
        IsActive = false;
        SetUpdated(operatorId);
    }

    /// <summary>
    /// 恢復（重新啟用）已停用 / 撤銷的歸屬，沿用原本的類別與生效期間。
    /// 期間是否仍有效等業務檢核由呼叫端（Command）負責。
    /// </summary>
    public void Reactivate(string? operatorId = null)
    {
        IsActive = true;
        SetUpdated(operatorId);
    }

    private void SetUpdated(string? operatorId)
    {
        UpdatedAtUtc = DateTimeOffset.UtcNow;
        UpdatedBy = operatorId;
    }

    private static void ValidateSupportPeriod(LabAssignmentType type, DateTimeOffset? expiryDate)
    {
        if (type == LabAssignmentType.Support && !expiryDate.HasValue)
            throw new ArgumentException("支援類別必須設定生效結束日。");
    }

    private static void ValidateInputs(Guid userId, int labId, Guid tenantLabId, DateTimeOffset effectiveDate, DateTimeOffset? expiryDate)
    {
        if (userId == Guid.Empty) throw new ArgumentException("UserId 不能為 Empty Guid。", nameof(userId));
        if (labId <= 0) throw new ArgumentOutOfRangeException(nameof(labId), "LabId 必須大於 0。");
        if (tenantLabId == Guid.Empty) throw new ArgumentException("TenantLabId 不能為 Empty Guid。", nameof(tenantLabId));
        if (expiryDate.HasValue && effectiveDate > expiryDate.Value) throw new ArgumentException("生效起始日不得大於生效結束日。");
    }

    public bool IsValidAt(DateTimeOffset referenceTime)
    {
        if (!IsActive) return false;
        var resolvedReference = TimeZoneInfo.ConvertTime(referenceTime, TaiwanTimeZone);
        if (resolvedReference < EffectiveDate) return false;
        if (ExpiryDate.HasValue && resolvedReference > ExpiryDate.Value) return false;
        return true;
    }

    private static DateTimeOffset GetCurrentTaiwanDateTimeOffset()
    {
        var nowUtc = DateTimeOffset.UtcNow;
        var taiwanDateTime = TimeZoneInfo.ConvertTime(nowUtc, TaiwanTimeZone);
        return new DateTimeOffset(taiwanDateTime.DateTime, TaiwanTimeZone.GetUtcOffset(taiwanDateTime.DateTime));
    }
}

/// <summary>
/// UserLabMapping 實體的 EF Core Fluent API 映射組態 (核心與外掛解耦設計)
/// 支援 IAuditable 稽核屬性與 MSSQL 2025 唯一性過濾索引
/// </summary>
public class UserLabMappingConfiguration : IEntityTypeConfiguration<UserLabMapping>
{
    public void Configure(EntityTypeBuilder<UserLabMapping> builder)
    {
        // 1. 資料表與 Schema 定義
        builder.ToTable("UserLabMappings", "core");

        // 2. 複合主鍵設定 (UserId + LabId [int])
        builder.HasKey(x => new { x.UserId, x.LabId });

        // 3. 業務與狀態屬性設定
        builder.Property(x => x.UserId)
            .IsRequired();

        builder.Property(x => x.LabId)
            .IsRequired();

        builder.Property(x => x.TenantLabId)
            .IsRequired();

        builder.Property(x => x.AssignmentType)
            .HasConversion<int>()
            .IsRequired();

        // IsPrimary 改為由 AssignmentType 計算的唯讀欄位，保留給既有 LINQ 查詢與視圖使用
        builder.Property(x => x.IsPrimary)
            .HasComputedColumnSql("CASE WHEN [AssignmentType] = 0 THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END")
            .ValueGeneratedOnAddOrUpdate();

        builder.Property(x => x.JobTitle)
            .HasMaxLength(50)
            .IsRequired(false);

        builder.Property(x => x.EffectiveDate)
            .HasColumnType("datetimeoffset(7)")
            .IsRequired();

        builder.Property(x => x.ExpiryDate)
            .HasColumnType("datetimeoffset(7)")
            .IsRequired(false);

        builder.Property(x => x.IsActive)
            .IsRequired()
            .HasDefaultValue(true);

        // 4. IAuditable 稽核欄位屬性設定 (帶時區之 DateTimeOffset 映射)
        builder.Property(x => x.CreatedAtUtc)
            .HasColumnType("datetimeoffset(7)")
            .HasDefaultValueSql("SYSDATETIMEOFFSET()")
            .IsRequired();

        builder.Property(x => x.CreatedBy)
            .HasMaxLength(100)
            .IsRequired(false);

        builder.Property(x => x.UpdatedAtUtc)
            .HasColumnType("datetimeoffset(7)")
            .IsRequired(false);

        builder.Property(x => x.UpdatedBy)
            .HasMaxLength(100)
            .IsRequired(false);

        // 5. 外鍵關係定義 (僅映射 Core 內部的 ApplicationUser 實體)
        builder.HasOne(x => x.User)
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("FK_UserLabMappings_Users_UserId");

        // 6. 索引設計 (針對外掛 LabId 與 TenantLabId 進行資料庫層級檢索優化)

        // MSSQL 2025 唯一性過濾索引：強制單一使用者在啟用狀態下僅能有一個 IsPrimary = 1 的主要實驗室
        builder.HasIndex(x => x.UserId)
            .IsUnique()
            .HasFilter("[AssignmentType] = 0 AND [IsActive] = 1")
            .HasDatabaseName("UX_UserLabMappings_OnePrimaryPerUser");

        // 多租戶（TenantLabId）快速查詢與資料隔離檢索索引
        builder.HasIndex(x => new { x.TenantLabId, x.UserId, x.IsActive })
            .HasDatabaseName("IX_UserLabMappings_TenantLabId_UserId");

        // 兼任與時效過濾檢索索引
        builder.HasIndex(x => new { x.UserId, x.IsActive, x.EffectiveDate, x.ExpiryDate })
            .HasDatabaseName("IX_UserLabMappings_EffectiveRange");

        // 新增優化索引：加速前端列表依使用者狀態與主實驗室排序的檢索效能
        builder.HasIndex(x => new { x.UserId, x.IsActive, x.AssignmentType })
            .HasDatabaseName("IX_UserLabMappings_User_Active_Primary");
    }
}