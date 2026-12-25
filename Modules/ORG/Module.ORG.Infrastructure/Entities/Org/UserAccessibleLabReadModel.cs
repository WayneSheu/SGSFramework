using System;
using System.Collections.Generic;
using System.Text;

namespace SGS.Modules.ORG.Infrastructure.Entities.Org
{
    /// <summary>
    /// 使用者可存取實驗室的讀取模型。
    /// </summary>
    public sealed record UserAccessibleLabReadModel
    {
        public required Guid UserId { get; init; }
        public required int LabId { get; init; }
        public required Guid TenantLabId { get; init; }
        public required string LabCode { get; init; }
        public required string LabName { get; init; }
        public required string Path { get; init; }
        public required int HierarchyLevel { get; init; }
        public required bool IsPrimary { get; init; }
        public required int ParentLabId { get; init; }

        public required Guid ParentTenantLabId { get; init; }
        public required string ParentLabCode { get; init; }
        public required string ParentLabName { get; init; }

        /// <summary>歸屬類別（0=主要、1=兼任、2=支援）</summary>
        public required SGSFramework.Core.Abstractions.Entities.Identities.LabAssignmentType AssignmentType { get; init; }

        /// <summary>歸屬生效日</summary>
        public required DateTimeOffset EffectiveDate { get; init; }

        /// <summary>歸屬失效日；null＝無期限</summary>
        public DateTimeOffset? ExpiryDate { get; init; }
    }
}
