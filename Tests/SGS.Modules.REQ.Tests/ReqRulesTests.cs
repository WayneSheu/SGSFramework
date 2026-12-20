using System.Text.Json.Nodes;
using FluentAssertions;
using SGS.Modules.REQ.Application.Ai;
using SGS.Modules.REQ.Application.Contracts;
using SGS.Modules.REQ.Application.Rules;
using SGS.Modules.REQ.Infrastructure.Entities;
using Xunit;

namespace SGS.Modules.REQ.Tests;

public sealed class ItemAndNumberingRulesTests
{
    [Fact]
    public void NextCode_Is_Per_Category_And_Never_Reuses_Gaps()
    {
        ItemRules.NextCode(RequirementCategory.FR, []).Should().Be("FR-001");
        ItemRules.NextCode(RequirementCategory.FR, ["FR-001", "FR-007", "NFR-002"]).Should().Be("FR-008");
        ItemRules.NextCode(RequirementCategory.NFR, ["FR-001", "NFR-002"]).Should().Be("NFR-003");
        ItemRules.NextCode(RequirementCategory.OutOfScope, []).Should().Be("OOS-001");
    }

    [Fact]
    public void DocumentNumbering_Uses_Year_Prefix()
    {
        DocumentNumbering.Next(2026, []).Should().Be("REQ-2026-0001");
        DocumentNumbering.Next(2026, ["REQ-2026-0009", "REQ-2025-0100"]).Should().Be("REQ-2026-0010");
    }

    [Theory]
    [InlineData("seg12", true)]
    [InlineData("p3,para5,tbl1.r2", true)]
    [InlineData("txt1,txt20", true)]
    [InlineData("manual", true)]
    [InlineData(null, true)]
    [InlineData("seg12; DROP TABLE", false)]
    [InlineData("page 3", false)]
    public void SourceRef_Format(string? value, bool valid) => ItemRules.IsValidSourceRef(value).Should().Be(valid);

    [Fact]
    public void Pert_Requires_All_Three_And_Ordering()
    {
        ItemRules.ValidateEstimates(null, null, null).Should().BeNull();
        ItemRules.ValidateEstimates(1, null, 3).Should().NotBeNull();
        ItemRules.ValidateEstimates(3, 2, 5).Should().NotBeNull();
        ItemRules.ValidateEstimates(1, 2, 5).Should().BeNull();
        ItemRules.PertExpected(1, 2, 5).Should().Be(2.3m);
    }

    [Fact]
    public void Item_Validation_Rejects_Out_Of_Range_Ambiguity()
    {
        ItemRules.Validate(new ItemInput(RequirementCategory.FR, MoscowPriority.Must, "t", "d", 0, null)).Should().NotBeNull();
        ItemRules.Validate(new ItemInput(RequirementCategory.FR, MoscowPriority.Must, "t", "d", 6, null)).Should().NotBeNull();
        ItemRules.Validate(new ItemInput(RequirementCategory.FR, MoscowPriority.Must, "t", "d", 3, "seg1")).Should().BeNull();
    }

    [Fact]
    public void Clarification_Threshold_Is_Three() =>
        Enumerable.Range(1, 5).Select(s => ClarificationRules.NeedsClarification((byte)s)).Should().Equal(false, false, true, true, true);

    [Fact]
    public void Clarification_Answer_Status()
    {
        ClarificationRules.ResolveStatus(new AnswerClarificationRequest(null, null, AcceptAssumption: true)).Should().Be(ClarificationStatus.AcceptedAsAssumption);
        ClarificationRules.ResolveStatus(new AnswerClarificationRequest("c", null)).Should().Be(ClarificationStatus.Answered);
        ClarificationRules.ValidateAnswer(new AnswerClarificationRequest("d", null)).Should().NotBeNull();
        ClarificationRules.ValidateAnswer(new AnswerClarificationRequest(null, null)).Should().NotBeNull();
    }
}

public sealed class DimensionAndReviewRulesTests
{
    private static RequirementDimensions Confirmed(string key, string value, string sourceRef = "txt1") =>
        new RequirementDimensions().With(key, new DimensionValue { Values = [value], State = DimensionState.Confirmed, SourceRef = sourceRef });

    [Fact]
    public void Normalize_Downgrades_Confirmed_With_Unknown_Source()
    {
        var dims = Confirmed(DimensionCatalog.DeploymentEnv, "on_premise", "seg99");
        var result = DimensionRules.Normalize(dims, new HashSet<string> { "txt1" });
        result.DeploymentEnv.State.Should().Be(DimensionState.Ambiguous);
    }

    [Fact]
    public void Normalize_Removes_Values_Outside_Catalog_And_Flags_Single_Select_Conflict()
    {
        var dims = new RequirementDimensions()
            .With(DimensionCatalog.DeploymentEnv, new DimensionValue { Values = ["mars_colony"], State = DimensionState.Confirmed, SourceRef = "txt1" })
            .With(DimensionCatalog.ExecutionMode, new DimensionValue { Values = ["async_batch", "realtime_streaming"], State = DimensionState.Confirmed, SourceRef = "txt1" });
        var result = DimensionRules.Normalize(dims, new HashSet<string> { "txt1" });
        result.DeploymentEnv.State.Should().Be(DimensionState.Missing);
        result.DeploymentEnv.Values.Should().BeEmpty();
        result.ExecutionMode.State.Should().Be(DimensionState.Ambiguous);
    }

    [Fact]
    public void ValidateManual_Rejects_Multiple_Values_For_Single_Select()
    {
        var dims = new RequirementDimensions().With(DimensionCatalog.MultiTenancy,
            new DimensionValue { Values = ["single_tenant", "strict_multi_tenant"], State = DimensionState.Confirmed });
        DimensionRules.ValidateManual(dims).Should().NotBeNull();
        DimensionRules.ValidateManual(new RequirementDimensions().With(DimensionCatalog.CoreUseCases,
            new DimensionValue { Values = ["rag_qa", "multimodal"], State = DimensionState.Confirmed })).Should().BeNull();
    }

    [Fact]
    public void SubmitBlockers_Require_FR_Resolved_Clarifications_And_Confirmed_Dimensions()
    {
        var item = new RequirementItem { Id = Guid.NewGuid(), ItemCode = "FR-001", Category = RequirementCategory.FR, AmbiguityScore = 4 };
        var data = new RequirementDocumentData();

        var blockers = ReviewRules.SubmitBlockers(data, [item], [], []);
        blockers.Should().Contain(b => b.Contains("FR-001"));
        blockers.Count(b => b.Contains("維度")).Should().Be(6);

        var dims = new RequirementDimensions();
        foreach (var key in DimensionCatalog.Keys)
        {
            var code = DimensionCatalog.Find(key)?.Options[0].Code ?? string.Empty;
            dims = dims.With(key, new DimensionValue { Values = [code], State = DimensionState.Confirmed, SourceRef = "txt1" });
        }
        var answered = new RequirementClarification { RequirementItemId = item.Id, TargetDimension = "item", ResolutionStatus = ClarificationStatus.AcceptedAsAssumption };
        ReviewRules.SubmitBlockers(new RequirementDocumentData { Dimensions = dims }, [item], [answered], []).Should().BeEmpty();
    }

    [Fact]
    public void Signoff_Enforces_Segregation_Of_Duties()
    {
        var submitter = Guid.NewGuid();
        var pm = Guid.NewGuid();
        ReviewRules.CanSign(submitter, submitter, SignoffRole.Architect, []).Should().NotBeNull();
        var signed = new[] { new RequirementSignoff { Role = SignoffRole.ProjectManager, UserId = pm, Decision = SignoffDecision.Approve } };
        ReviewRules.CanSign(pm, submitter, SignoffRole.Architect, signed).Should().NotBeNull("同一人不得簽兩個角色");
        ReviewRules.CanSign(Guid.NewGuid(), submitter, SignoffRole.ProjectManager, signed).Should().NotBeNull("角色已簽");
        ReviewRules.CanSign(Guid.NewGuid(), submitter, SignoffRole.Architect, signed).Should().BeNull();
        ReviewRules.AllApproved(signed).Should().BeFalse();
    }
}

public sealed class ArchitectureGuardTests
{
    private static RequirementDimensions Dims(params (string Key, string Value)[] values)
    {
        var d = new RequirementDimensions();
        foreach (var (k, v) in values) d = d.With(k, new DimensionValue { Values = [v], State = DimensionState.Confirmed, SourceRef = "txt1" });
        return d;
    }

    private static RequirementItem Item(RequirementCategory c, string title, string desc = "說明", byte score = 1, MoscowPriority m = MoscowPriority.Should) =>
        new() { Category = c, Title = title, Description = desc, AmbiguityScore = score, MoscowPriority = m };

    [Fact]
    public void OnPremise_With_Cloud_Model_Is_Error()
    {
        var findings = ArchitectureGuardRules.Evaluate(Dims((DimensionCatalog.DeploymentEnv, "on_premise")),
            [Item(RequirementCategory.FR, "智慧摘要", "串接 Azure OpenAI 產生摘要")]);
        findings.Should().ContainSingle(f => f.Code == "REQ.GUARD.ONPREM_CLOUD_MODEL" && f.Severity == ArchitectureGuardRules.Error);

        ArchitectureGuardRules.Evaluate(Dims((DimensionCatalog.DeploymentEnv, "private_vpc")),
            [Item(RequirementCategory.FR, "智慧摘要", "串接 Azure OpenAI 產生摘要")]).Should().BeEmpty();
    }

    [Fact]
    public void Strict_Tenant_Without_Isolation_Nfr_Is_Warning()
    {
        var dims = Dims((DimensionCatalog.MultiTenancy, "strict_multi_tenant"));
        ArchitectureGuardRules.Evaluate(dims, [Item(RequirementCategory.FR, "登入")])
            .Should().ContainSingle(f => f.Code == "REQ.GUARD.STRICT_TENANT_ISOLATION");
        ArchitectureGuardRules.Evaluate(dims, [Item(RequirementCategory.NFR, "租戶資料隔離", "各租戶資料以 TenantId 隔離")])
            .Should().NotContain(f => f.Code == "REQ.GUARD.STRICT_TENANT_ISOLATION");
    }

    [Fact]
    public void Realtime_Without_Latency_And_Highly_Ambiguous_Must()
    {
        var findings = ArchitectureGuardRules.Evaluate(Dims((DimensionCatalog.ExecutionMode, "realtime_streaming")),
            [Item(RequirementCategory.FR, "即時字幕", score: 4, m: MoscowPriority.Must)]);
        findings.Select(f => f.Code).Should().Contain(["REQ.GUARD.REALTIME_LATENCY", "REQ.GUARD.MUST_HIGHLY_AMBIGUOUS"]);
        findings.Should().OnlyContain(f => f.Severity == ArchitectureGuardRules.Warning);
    }
}

public sealed class CanonicalHashTests
{
    [Fact]
    public void Canonical_Json_Is_Order_Independent_And_Golden()
    {
        var a = CanonicalJson.Canonicalize("""{"b":1,"a":{"y":"é","x":[3,1]}}""");
        var b = CanonicalJson.Canonicalize("""{ "a": { "x": [3, 1], "y": "e\u0301" }, "b": 1.0 }""");
        a.Should().Be(b);
        a.Should().Be("""{"a":{"x":[3,1],"y":"é"},"b":1}""");
        CanonicalJson.Sha256("abc").Should().Be("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
    }

    [Fact]
    public void Baseline_Hash_Ignores_Row_Order_And_Timestamps()
    {
        var doc = new RequirementDocument { DocumentNo = "REQ-2026-0001", Title = "LIMS", DataJson = ReqJson.WriteData(new RequirementDocumentData { Summary = "s" }) };
        var i1 = new RequirementItem { Id = Guid.NewGuid(), ItemCode = "FR-001", Title = "A", Description = "a", AmbiguityScore = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch };
        var i2 = new RequirementItem { Id = Guid.NewGuid(), ItemCode = "FR-002", Title = "B", Description = "b", AmbiguityScore = 2 };
        var h1 = BaselinePayload.Hash(doc, [i1, i2], []);
        i1.CreatedAtUtc = DateTimeOffset.UtcNow;
        var h2 = BaselinePayload.Hash(doc, [i2, i1], []);
        h1.Sha256.Should().Be(h2.Sha256);

        i2.Title = "B2";
        BaselinePayload.Hash(doc, [i1, i2], []).Sha256.Should().NotBe(h1.Sha256);
        JsonNode.Parse(h1.Canonical).Should().NotBeNull();
    }
}

public sealed class ExtractionMergeTests
{
    private static readonly HashSet<string> Refs = ["txt1", "txt2", "txt3"];

    private static AiExtractionOutput Output(Action<AiExtractionOutput> configure)
    {
        var o = new AiExtractionOutput();
        configure(o);
        return o;
    }

    [Fact]
    public void Items_Without_Traceable_Source_Are_Dropped()
    {
        var result = ExtractionMergeRules.Merge([Output(o =>
        {
            o.Items.Add(new AiItem { Category = "FR", Title = "產生報告", Description = "d", AmbiguityScore = 1, SourceRef = "txt1" });
            o.Items.Add(new AiItem { Category = "FR", Title = "幻覺需求", Description = "d", AmbiguityScore = 1, SourceRef = "seg99" });
            o.Items.Add(new AiItem { Category = "NFR", Title = "保存十年", Description = "d", AmbiguityScore = 2, SourceRef = "txt3, seg50" });
        })], Refs);

        result.Items.Select(i => i.Title).Should().Equal("產生報告", "保存十年");
        result.Items[1].SourceRef.Should().Be("txt3");
        result.Notes.Should().Contain(n => n.Contains("剔除 1 筆"));
    }

    [Fact]
    public void Conflicting_Confirmed_Values_Across_Chunks_Become_Ambiguous()
    {
        var a = Output(o => o.Dimensions.DeploymentEnv = new AiDimension { Values = ["on_premise"], State = "CONFIRMED", SourceRef = "txt1" });
        var b = Output(o => o.Dimensions.DeploymentEnv = new AiDimension { Values = ["public_saas"], State = "CONFIRMED", SourceRef = "txt2" });
        var c = Output(o => o.Dimensions.CoreUseCases = new AiDimension { Values = ["rag_qa"], State = "CONFIRMED", SourceRef = "txt2" });
        var d = Output(o => o.Dimensions.CoreUseCases = new AiDimension { Values = ["multimodal"], State = "CONFIRMED", SourceRef = "txt3" });

        var result = ExtractionMergeRules.Merge([a, b, c, d], Refs);
        result.Dimensions.DeploymentEnv.State.Should().Be(DimensionState.Ambiguous);
        result.Dimensions.CoreUseCases.State.Should().Be(DimensionState.Confirmed);
        result.Dimensions.CoreUseCases.Values.Should().BeEquivalentTo(["rag_qa", "multimodal"]);
    }

    [Fact]
    public void Duplicate_Items_Merge_And_Missing_Clarifications_Are_Generated()
    {
        var a = Output(o => o.Items.Add(new AiItem { Category = "FR", Moscow = "Should", Title = "報告 PDF 產生", Description = "d", AmbiguityScore = 2, SourceRef = "txt1" }));
        var b = Output(o => o.Items.Add(new AiItem { Category = "FR", Moscow = "Must", Title = "報告PDF產生", Description = "d", AmbiguityScore = 4, SourceRef = "txt2" }));

        var result = ExtractionMergeRules.Merge([a, b], Refs);
        result.Items.Should().ContainSingle();
        result.Items[0].Moscow.Should().Be(MoscowPriority.Must);
        result.Items[0].AmbiguityScore.Should().Be(4);
        result.Items[0].SourceRef.Should().Be("txt1,txt2");
        // 一題條目題（模糊度 4）+ 六題維度題（全部 Missing）
        result.Clarifications.Should().HaveCount(7);
        result.Clarifications.Should().ContainSingle(c => c.ItemIndex == 0);
        result.Clarifications.Should().OnlyContain(c => c.DefaultQuoteAssumption.Length > 0);
    }

    [Fact]
    public void Model_Clarification_Maps_Item_Index_Across_Chunks()
    {
        var a = Output(o => o.Items.Add(new AiItem { Title = "X", Description = "d", AmbiguityScore = 1, SourceRef = "txt1" }));
        var b = Output(o =>
        {
            o.Items.Add(new AiItem { Title = "Y", Description = "d", AmbiguityScore = 3, SourceRef = "txt2" });
            o.Clarifications.Add(new AiClarification { Target = "item", ItemIndex = 0, Question = "Y 的稽核軌跡？", DefaultQuoteAssumption = "僅記錄最後修改者",
                OptionAStrict = new AiOption { Title = "完整稽核" }, OptionBFlexible = new AiOption { Title = "不記錄" }, OptionCRecommended = new AiOption { Title = "記錄關鍵欄位" } });
        });
        var result = ExtractionMergeRules.Merge([a, b], Refs);
        result.Clarifications.Should().ContainSingle(c => c.Target == "item" && c.ItemIndex == 1 && c.Question == "Y 的稽核軌跡？");
    }

    [Fact]
    public void Chunk_Respects_Size_Without_Splitting_Blocks()
    {
        var blocks = Enumerable.Range(1, 10).Select(i => new SourceBlock($"txt{i}", null, new string('字', 400))).ToList();
        var chunks = ExtractionMergeRules.Chunk(blocks, 1000);
        chunks.Should().HaveCount(5);
        chunks.SelectMany(c => c).Select(b => b.Ref).Should().Equal(blocks.Select(b => b.Ref));
    }
}
