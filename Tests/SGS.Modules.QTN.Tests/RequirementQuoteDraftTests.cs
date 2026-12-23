using System.Runtime.CompilerServices;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using SGS.Modules.QTN.Application.Services;
using SGS.Modules.QTN.Infrastructure.Dbcontexts;
using SGS.Modules.QTN.Infrastructure.Entities;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.ProjectContracts;
using Xunit;

namespace SGS.Modules.QTN.Tests;

/// <summary>REQ 凍結基準 → QTN 報價草稿（Core 契約 IRequirementQuoteDraft）：階層、PERT、冪等、404／403、草稿狀態與稽核軌跡</summary>
public class RequirementQuoteDraftTests
{
    private static readonly Guid Sales = Guid.NewGuid();
    private static readonly Guid TechLead = Guid.NewGuid();
    private static readonly Guid Outsider = Guid.NewGuid();
    private static readonly byte[] Rv = [1, 2, 3, 4, 5, 6, 7, 8];
    private const string Sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private sealed record Env(RequirementQuoteDraftService Svc, QTNDbContext Db, Guid OpportunityId, Guid RoleId);

    private static async Task<Env> CreateAsync()
    {
        var options = new DbContextOptionsBuilder<QTNDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        var db = new QTNDbContext(options);

        var custId = Guid.NewGuid();
        var oppId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        db.Customers.Add(new Customer { Id = custId, Code = "C1", Name = "客戶", CreatedBy = "seed", RowVersion = Rv });
        db.RateRoles.Add(new RateRole { Id = Guid.NewGuid(), Code = "QA", Name = "測試", BaseCostRate = 5000, BaseListRate = 9000, SortOrder = 2, CreatedBy = "seed", RowVersion = Rv });
        db.RateRoles.Add(new RateRole { Id = roleId, Code = "SA", Name = "系統分析師", BaseCostRate = 6000, BaseListRate = 12000, SortOrder = 1, CreatedBy = "seed", RowVersion = Rv });
        var o = new Opportunity
        {
            Id = oppId, CustomerId = custId, OpportunityNo = "OP-2026-001", Title = "商機", PricingModel = PricingModel.FixedPrice, CreatedBy = "seed", RowVersion = Rv
        };
        o.Members.Add(new OpportunityMember { Id = Guid.NewGuid(), OpportunityId = oppId, UserId = Sales, Role = OpportunityRole.Sales, CreatedBy = "seed" });
        o.Members.Add(new OpportunityMember { Id = Guid.NewGuid(), OpportunityId = oppId, UserId = TechLead, Role = OpportunityRole.TechLead, CreatedBy = "seed" });
        db.Opportunities.Add(o);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var clock = TimeProvider.System;
        var userManager = (UserManager<ApplicationUser>)RuntimeHelpers.GetUninitializedObject(typeof(UserManager<ApplicationUser>));
        var notifier = new QtnMailNotifier(userManager, clock, NullLogger<QtnMailNotifier>.Instance);
        var quotes = new QuoteService(db, new QtnAccess(db), notifier, new NullQuoteContractIntegration(), clock);
        return new Env(new RequirementQuoteDraftService(quotes), db, oppId, roleId);
    }

    private static RequirementQuoteRequest Request(Guid opportunityId, Guid userId, Guid? baselineId = null) => new(
        opportunityId, baselineId ?? Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"), "REQ-2026-007", 3, Sha, "需求報價", userId, "業務甲",
        [
            // 刻意讓子節點排在上層之前，驗證會依 ParentKey 重新排序
            new RequirementQuoteItem("E1-T1", "E1", "登入頁", "登入畫面", "Development", 2m, 3m, 7m, "FR-001"),
            new RequirementQuoteItem("E1", null, "帳號模組", "帳號管理", "analysis", 0m, 0m, 0m, null),
            new RequirementQuoteItem("E1-T2", "E1", "整合測試", null, "QualityAssurance", 1m, 2m, 3m, "FR-002"),
            new RequirementQuoteItem("E2", null, "部署", null, "不存在的階段", 1m, 1m, 1m, null)
        ],
        ["客戶提供測試環境", "沿用既有 AD 帳號"],
        ["行動 App"]);

    [Fact]
    public async Task Opportunity_Lookup_Lists_Only_Open_Opportunities_Where_User_Is_Sales()
    {
        var env = await CreateAsync();
        var lookup = new RequirementOpportunityLookup(new QtnAccess(env.Db));

        var row = (await lookup.SearchAsync(Sales, "2026-001", 50)).Should().ContainSingle().Subject;
        row.Should().Be(new RequirementOpportunityInfo(env.OpportunityId, "OP-2026-001", "商機", "客戶", false));
        (await lookup.SearchAsync(Sales, "查無此商機", 50)).Should().BeEmpty();
        (await lookup.SearchAsync(TechLead, null, 50)).Should().BeEmpty("非業務不能建立報價");
        (await lookup.GetManyAsync(TechLead, [env.OpportunityId])).Should().ContainKey(env.OpportunityId, "成員仍可看到名稱");
        (await lookup.GetManyAsync(Outsider, [env.OpportunityId])).Should().BeEmpty();

        (await env.Svc.CreateDraftAsync(Request(env.OpportunityId, Sales))).Succeeded.Should().BeTrue();
        (await lookup.SearchAsync(Sales, null, 50)).Should().ContainSingle().Which.HasQuotes.Should().BeTrue();

        var entity = await env.Db.Opportunities.FirstAsync(o => o.Id == env.OpportunityId);
        entity.Status = OpportunityStatus.Lost;
        await env.Db.SaveChangesAsync();
        (await lookup.SearchAsync(Sales, null, 50)).Should().BeEmpty();
    }

    [Fact]
    public async Task Creates_Draft_With_Hierarchy_And_Pert_Effort()
    {
        var env = await CreateAsync();

        var result = await env.Svc.CreateDraftAsync(Request(env.OpportunityId, Sales));

        result.Succeeded.Should().BeTrue(result.Error);
        result.StatusCode.Should().Be(200);
        var value = result.Value;
        Assert.NotNull(value);
        value.AlreadyExisted.Should().BeFalse();
        value.QuoteNo.Should().StartWith("QT-FP-");

        var q = await env.Db.QuoteVersions.AsNoTracking().Include(x => x.WbsItems).ThenInclude(w => w.Allocations).Include(x => x.Clauses)
            .FirstAsync(x => x.Id == value.QuoteVersionId);
        q.Status.Should().Be(QuoteStatus.Draft);
        q.IsLocked.Should().BeFalse();
        q.SubmittedAt.Should().BeNull();
        q.ApprovalCycle.Should().Be(0);
        q.VersionLabel.Should().Be("v1.0");
        q.Notes.Should().StartWith(QuoteService.RequirementMarker(Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee")))
            .And.Contain("REQ-2026-007").And.Contain("v3").And.Contain(Sha).And.Contain("客戶提供測試環境").And.Contain("行動 App");
        q.Clauses.Should().Contain(c => c.Code == "REQ-ASSUMPTIONS" && c.Body.Contains("沿用既有 AD 帳號"));
        q.Clauses.Should().Contain(c => c.Code == "REQ-EXCLUSIONS" && c.Body.Contains("行動 App"));

        q.WbsItems.Should().HaveCount(4);
        var epic = q.WbsItems.Single(w => w.Name == "帳號模組");
        epic.ParentId.Should().BeNull();
        epic.Phase.Should().Be(WbsPhase.Analysis);
        epic.Allocations.Should().BeEmpty();

        var login = q.WbsItems.Single(w => w.Name == "登入頁");
        login.ParentId.Should().Be(epic.Id);
        login.Deliverable.Should().Be("[FR-001] 登入畫面");
        var a = login.Allocations.Single();
        a.RateRoleId.Should().Be(env.RoleId, "預設取排序最前的啟用角色");
        (a.Optimistic, a.MostLikely, a.Pessimistic).Should().Be((2m, 3m, 7m));
        a.ExpectedDays.Should().Be(3.5m); // (2 + 4×3 + 7) / 6
        a.QuotedDays.Should().Be(3.5m);   // 係數 1.0 × 1.0

        q.WbsItems.Single(w => w.Name == "整合測試").ParentId.Should().Be(epic.Id);
        q.WbsItems.Single(w => w.Name == "部署").Phase.Should().Be(WbsPhase.Development, "無法對應的階段歸入開發");
        q.TotalQuotedDays.Should().Be(3.5m + 2m + 1m);

        var log = await env.Db.ApprovalLogs.AsNoTracking().SingleAsync(l => l.QuoteVersionId == q.Id);
        log.Action.Should().Be(QuoteLogAction.Created);
        log.ActorUserId.Should().Be(Sales);
        log.Message.Should().Contain("REQ-2026-007");
    }

    [Fact]
    public async Task Second_Call_Returns_Existing_Draft_And_Creates_Nothing()
    {
        var env = await CreateAsync();
        var first = await env.Svc.CreateDraftAsync(Request(env.OpportunityId, Sales));
        var quotes = await env.Db.QuoteVersions.CountAsync();
        var items = await env.Db.QuoteWbsItems.CountAsync();
        var logs = await env.Db.ApprovalLogs.CountAsync();

        var second = await env.Svc.CreateDraftAsync(Request(env.OpportunityId, Sales));

        second.Succeeded.Should().BeTrue();
        Assert.NotNull(first.Value);
        Assert.NotNull(second.Value);
        second.Value.AlreadyExisted.Should().BeTrue();
        second.Value.QuoteVersionId.Should().Be(first.Value.QuoteVersionId);
        second.Value.QuoteNo.Should().Be(first.Value.QuoteNo);
        (await env.Db.QuoteVersions.CountAsync()).Should().Be(quotes);
        (await env.Db.QuoteWbsItems.CountAsync()).Should().Be(items);
        (await env.Db.ApprovalLogs.CountAsync()).Should().Be(logs);
    }

    [Fact]
    public async Task Other_Baseline_On_Quoted_Opportunity_Is_Conflict()
    {
        var env = await CreateAsync();
        await env.Svc.CreateDraftAsync(Request(env.OpportunityId, Sales));

        var other = await env.Svc.CreateDraftAsync(Request(env.OpportunityId, Sales, Guid.NewGuid()));

        other.StatusCode.Should().Be(409);
        (await env.Db.QuoteVersions.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Missing_Opportunity_Is_404()
    {
        var env = await CreateAsync();

        var result = await env.Svc.CreateDraftAsync(Request(Guid.NewGuid(), Sales));

        result.Succeeded.Should().BeFalse();
        result.StatusCode.Should().Be(404);
        (await env.Db.QuoteVersions.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Non_Member_Is_404_To_Hide_Existence()
    {
        var env = await CreateAsync();

        var result = await env.Svc.CreateDraftAsync(Request(env.OpportunityId, Outsider));

        result.StatusCode.Should().Be(404);
    }

    [Fact]
    public async Task Member_Without_Sales_Role_Is_403()
    {
        var env = await CreateAsync();

        var result = await env.Svc.CreateDraftAsync(Request(env.OpportunityId, TechLead));

        result.Succeeded.Should().BeFalse();
        result.StatusCode.Should().Be(403);
        (await env.Db.QuoteVersions.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Invalid_Pert_Is_400_And_Writes_Nothing()
    {
        var env = await CreateAsync();
        var request = Request(env.OpportunityId, Sales) with
        {
            Items = [new RequirementQuoteItem("T1", null, "錯誤估算", null, null, 5m, 3m, 4m, null)]
        };

        var result = await env.Svc.CreateDraftAsync(request);

        result.StatusCode.Should().Be(400);
        (await env.Db.QuoteVersions.CountAsync()).Should().Be(0);
        (await env.Db.QuoteWbsItems.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Unknown_Parent_Key_Is_400()
    {
        var env = await CreateAsync();
        var request = Request(env.OpportunityId, Sales) with
        {
            Items = [new RequirementQuoteItem("T1", "NOPE", "孤兒", null, null, 1m, 1m, 1m, null)]
        };

        (await env.Svc.CreateDraftAsync(request)).StatusCode.Should().Be(400);
    }
}
