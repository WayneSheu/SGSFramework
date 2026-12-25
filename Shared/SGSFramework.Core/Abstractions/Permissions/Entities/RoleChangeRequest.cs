using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SGSFramework.Core.Abstractions.Entities.Identities;
using System;
using System.ComponentModel;
using SGSFramework.Core.Abstractions.Statuses;

namespace SGSFramework.Core.Abstractions.Permissions.Entities
{
    /// <summary>
    /// 角色權限變更申請（Maker-Checker 雙重審批）。
    /// 提出者 (Maker) 送出後不會立即生效，須由另一位具審核權限者 (Checker) 核准才套用。
    /// </summary>
    [DisplayName("角色權限變更申請")]
    [Comment("角色權限變更申請，用於管理角色權限的變更流程。")]
    public class RoleChangeRequest
    {
        [DisplayName("識別主鍵")]
        [Comment("識別主鍵")]
        public Guid Id { get; set; } = Guid.NewGuid();
        
        [DisplayName("角色識別鍵")]
        [Comment("角色識別鍵")]  
        public Guid RoleId { get; set; }

        [DisplayName("角色名稱")]
        [Comment("角色名稱")]   
        public string RoleName { get; set; } = string.Empty;

        /// <summary>核准後要套用的完整權限鍵清單（JSON 陣列）</summary>
        [DisplayName("目標權限鍵清單")]
        [Comment("核准後要套用的完整權限鍵清單（JSON 陣列）")]
        public string TargetPermissionKeys { get; set; } = "[]";

        /// <summary>相對於送出當下的新增權限（JSON 陣列）</summary>
        [DisplayName("新增權限鍵清單")]
        [Comment("相對於送出當下的新增權限（JSON 陣列）")]
        public string AddedPermissionKeys { get; set; } = "[]";

        /// <summary>相對於送出當下的移除權限（JSON 陣列）</summary>
        [DisplayName("移除權限鍵清單")]
        [Comment("相對於送出當下的移除權限（JSON 陣列）")]
        public string RemovedPermissionKeys { get; set; } = "[]";

        /// <summary>送出當下的角色成員數（影響範圍）</summary>
        [DisplayName("影響使用者數")]
        [Comment("送出當下的角色成員數（影響範圍）")]
        public int AffectedUserCount { get; set; }

        [DisplayName("申請狀態")]
        [Comment("申請狀態")]   
        public RoleChangeRequestStatus Status { get; set; } = RoleChangeRequestStatus.Pending;

        /// <summary>提出者說明（變更原因）</summary>
        [DisplayName("申請原因")]
        [Comment("提出者說明（變更原因）")]
        public string? RequestReason { get; set; }

        [DisplayName("申請者識別鍵")]
        [Comment("申請者識別鍵")]
        public Guid RequestedBy { get; set; }

        [DisplayName("申請者名稱")]
        [Comment("申請者名稱")]  
        public string RequestedByName { get; set; } = string.Empty;

        [DisplayName("申請時間")]
        [Comment("申請時間")]   
        public DateTimeOffset RequestedAt { get; set; } = DateTimeOffset.UtcNow;

        [DisplayName("審核者識別鍵")]
        [Comment("審核者識別鍵")]
        public Guid? ReviewedBy { get; set; }

        [DisplayName("審核者名稱")]
        [Comment("審核者名稱")]
        public string? ReviewedByName { get; set; }

        [DisplayName("審核時間")]
        [Comment("審核時間")]   
        public DateTimeOffset? ReviewedAt { get; set; }

        [DisplayName("審核意見")]
        [Comment("審核意見")]   
        public string? ReviewComment { get; set; }

        /// <summary>
        /// 送出申請當下的角色狀態。送審期間角色標示為「待審核」，審核結束（核准 / 駁回 / 撤回）後據此恢復；
        /// 原為「啟用中」者送審期間仍維持既有權限，原為「待審核」（新建角色）者核准時一併啟用。
        /// </summary>
        [DisplayName("送出申請當下的角色狀態")]
        [Comment("送出申請當下的角色狀態")]
        public RoleStatus? PreviousRoleStatus { get; set; }
    }

    [StatusEnum("core.roleChangeRequest", "角色異動申請狀態")]
    public enum RoleChangeRequestStatus
    {
        /// <summary>
        /// 待審核
        /// </summary>
        [System.ComponentModel.DataAnnotations.Display(Name = "待審核", Description = "待審核")]
        [StatusTone(StatusTones.Warning)]
        Pending = 0,
        /// <summary>
        /// 核准
        /// </summary>
        [System.ComponentModel.DataAnnotations.Display(Name = "已核准", Description = "核准")]
        [StatusTone(StatusTones.Success)]
        Approved = 1,
        /// <summary>
        /// 駁回
        /// </summary>
        [System.ComponentModel.DataAnnotations.Display(Name = "已駁回", Description = "駁回")]
        [StatusTone(StatusTones.Danger)]
        Rejected = 2,
        /// <summary>
        /// 撤消
        /// </summary>
        [System.ComponentModel.DataAnnotations.Display(Name = "已撤消", Description = "撤消")]
        [StatusTone(StatusTones.Neutral)]
        Cancelled = 3
    }

    public class RoleChangeRequestConfiguration : IEntityTypeConfiguration<RoleChangeRequest>
    {
        public void Configure(EntityTypeBuilder<RoleChangeRequest> builder)
        {
            ArgumentNullException.ThrowIfNull(builder);

            builder.ToTable("RoleChangeRequests", "core");
            builder.HasKey(x => x.Id);
            builder.Property(x => x.RoleName).HasMaxLength(256).IsRequired();
            builder.Property(x => x.RequestedByName).HasMaxLength(256).IsRequired();
            builder.Property(x => x.ReviewedByName).HasMaxLength(256);
            builder.Property(x => x.RequestReason).HasMaxLength(1000);
            builder.Property(x => x.ReviewComment).HasMaxLength(1000);
            builder.HasIndex(x => new { x.Status, x.RequestedAt });
            builder.HasIndex(x => x.RoleId);
        }
    }

    /// <summary>
    /// 職能分立規則 (SoD, Separation of Duties)：兩項互斥權限不得同時存在於同一角色。
    /// 例如「建立付款單」與「核准付款單」。
    /// </summary>
    [DisplayName("職能分立規則")]
    [Comment("職能分立規則 (SoD, Separation of Duties)：兩項互斥權限不得同時存在於同一角色。例如「建立付款單」與「核准付款單」。")]
    public class SodRule
    {
        [DisplayName("識別主鍵")]
        [Comment("識別主鍵")]
        public Guid Id { get; set; } = Guid.NewGuid();

        [DisplayName("規則名稱")]
        [Comment("規則名稱")]
        public string Name { get; set; } = string.Empty;

        [DisplayName("規則說明")]
        [Comment("規則說明")]   
        public string? Description { get; set; }

        [DisplayName("權限鍵 A")]
        [Comment("權限鍵 A")]  
        public string PermissionKeyA { get; set; } = string.Empty;

        [DisplayName("權限鍵 B")]
        [Comment("權限鍵 B")]  
        public string PermissionKeyB { get; set; } = string.Empty;

        [DisplayName("是否啟用")]
        [Comment("是否啟用")]   
        public bool IsEnabled { get; set; } = true;
        
        [DisplayName("建立者")]
        [Comment("建立者")]    
        public string? CreatedBy { get; set; }

        [DisplayName("建立時間")]
        [Comment("建立時間")]   
        public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    }

    public class SodRuleConfiguration : IEntityTypeConfiguration<SodRule>
    {
        public void Configure(EntityTypeBuilder<SodRule> builder)
        {
            ArgumentNullException.ThrowIfNull(builder);

            builder.ToTable("SodRules", "core");
            builder.HasKey(x => x.Id);
            builder.Property(x => x.Name).HasMaxLength(200).IsRequired();
            builder.Property(x => x.Description).HasMaxLength(1000);
            builder.Property(x => x.PermissionKeyA).HasMaxLength(256).IsRequired();
            builder.Property(x => x.PermissionKeyB).HasMaxLength(256).IsRequired();
            builder.Property(x => x.CreatedBy).HasMaxLength(256);
        }
    }
}
