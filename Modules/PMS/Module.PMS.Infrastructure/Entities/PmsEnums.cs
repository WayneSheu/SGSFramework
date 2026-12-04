using System.Text.Json.Serialization;
using SGSFramework.Core.Abstractions.Statuses;

namespace SGS.Modules.PMS.Infrastructure.Entities;

/// <summary>專案生命週期六階段（SOP 3.2）。數值順序即推進順序。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ProjectPhase
{
    Initiation = 1,
    Requirement = 2,
    Design = 3,
    Development = 4,
    Testing = 5,
    DeployClose = 6
}

/// <summary>專案所處期別：UAT 驗收期／SLA 維運期（SOP 5.4）。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ProjectStage
{
    Uat = 0,
    Sla = 1
}

[JsonConverter(typeof(JsonStringEnumConverter))]
[StatusEnum("pms.project", "專案狀態")]
public enum ProjectStatus
{
    [System.ComponentModel.DataAnnotations.Display(Name = "進行中")]
    [StatusTone(StatusTones.Success)]
    Active = 0,
    [System.ComponentModel.DataAnnotations.Display(Name = "已結案")]
    [StatusTone(StatusTones.Neutral)]
    Closed = 1,
    [System.ComponentModel.DataAnnotations.Display(Name = "已作廢")]
    [StatusTone(StatusTones.Danger)]
    Voided = 2
}

/// <summary>RACI 角色（SOP 2.2）。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RaciRole
{
    Pm = 1,
    TechLead = 2,
    Be = 3,
    Fe = 4,
    Stakeholder = 5
}

/// <summary>SSDLC 四道強制卡控節點（SOP 3.3）。數值順序即放行順序。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GateKind
{
    Design = 1,
    Build = 2,
    Verification = 3,
    Release = 4
}

[JsonConverter(typeof(JsonStringEnumConverter))]
[StatusEnum("pms.gate", "卡控節點狀態")]
public enum GateStatus
{
    [System.ComponentModel.DataAnnotations.Display(Name = "待放行")]
    [StatusTone(StatusTones.Warning)]
    Pending = 0,
    [System.ComponentModel.DataAnnotations.Display(Name = "已放行")]
    [StatusTone(StatusTones.Success)]
    Approved = 1,
    [System.ComponentModel.DataAnnotations.Display(Name = "已退回")]
    [StatusTone(StatusTones.Danger)]
    Rejected = 2
}

/// <summary>專案代號保留狀態：核發後永不重用。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
[StatusEnum("pms.projectCode", "專案代號狀態")]
public enum ProjectCodeStatus
{
    [System.ComponentModel.DataAnnotations.Display(Name = "保留中")]
    [StatusTone(StatusTones.Info)]
    Reserved = 0,
    [System.ComponentModel.DataAnnotations.Display(Name = "使用中")]
    [StatusTone(StatusTones.Success)]
    Active = 1,
    [System.ComponentModel.DataAnnotations.Display(Name = "已停用")]
    [StatusTone(StatusTones.Neutral)]
    Retired = 2
}

/// <summary>檔名命名類型（SOP 5.5）。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum NamingKind
{
    General = 0,
    Issue = 1,
    Module = 2
}
