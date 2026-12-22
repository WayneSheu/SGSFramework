using FluentAssertions;
using SGS.Modules.REQ.Application.Rules;
using Xunit;

namespace SGS.Modules.REQ.Tests;

public sealed class ArtifactRulesTests
{
    [Fact]
    public void Mermaid_Is_Extracted_From_Fence_And_Sanitized()
    {
        var reply = "<think>想一下</think>以下是圖：\n```mermaid\n%%{init: {'securityLevel':'loose'}}%%\nflowchart TD\n  A[\"收樣\"] --> B[\"檢驗<b>報告</b>\"]\n  click A \"javascript:alert(1)\"\n```\n說明文字";
        var code = ArtifactRules.SanitizeMermaid(ArtifactRules.ExtractMermaid(reply));
        code.Should().StartWith("flowchart TD");
        code.Should().NotContain("click").And.NotContain("%%{").And.NotContain("<b>").And.NotContain("javascript");
        ArtifactRules.LooksLikeMermaid(code).Should().BeTrue();
    }

    [Theory]
    [InlineData("這不是圖", false)]
    [InlineData("sequenceDiagram\n A->>B: hi", true)]
    [InlineData("%% 註解\nerDiagram\n A ||--o{ B : has", true)]
    [InlineData("flowchartx", false)]
    [InlineData("stateDiagram-v2\n [*] --> A", true)]
    public void LooksLikeMermaid_Checks_First_Line(string source, bool expected) =>
        ArtifactRules.LooksLikeMermaid(source).Should().Be(expected);

    [Fact]
    public void Html_Prototype_Strips_External_Resources_And_Injects_Csp()
    {
        const string html = """
            ```html
            <html><head><title>x</title><link rel="stylesheet" href="https://cdn.example/x.css">
            <meta http-equiv="refresh" content="0;url=https://evil">
            <meta http-equiv="Content-Security-Policy" content="default-src *">
            <style>@import url("https://evil/a.css"); body{background:url(https://evil/b.png)}</style>
            <script src="https://cdn.example/jq.js"></script>
            </head><body>
            <img src="https://evil/track.png"><a href="javascript:alert(1)">x</a><a href='//evil/a'>y</a>
            <form action="https://evil/steal"><input></form>
            <iframe src="https://evil"></iframe><object data="x"></object><embed src="x">
            <script>document.getElementById('a');</script>
            </body></html>
            ```
            """;
        var s = ArtifactRules.SanitizeHtml(ArtifactRules.ExtractHtml(html));
        s.Should().NotContainAny("https://", "//evil", "javascript:", "<iframe", "<object", "<embed", "<link", "refresh", "@import", "default-src *");
        s.Should().Contain(ArtifactRules.PrototypeCsp);
        s.IndexOf("Content-Security-Policy", StringComparison.Ordinal).Should().BeLessThan(s.IndexOf("<title>", StringComparison.Ordinal), "CSP 須在 head 最前面");
        s.Should().Contain("document.getElementById", "內嵌腳本保留以便原型互動");
    }

    [Fact]
    public void Html_Fragment_Is_Wrapped()
    {
        var s = ArtifactRules.SanitizeHtml(ArtifactRules.ExtractHtml("好的：<div>清單</div>"));
        s.Should().StartWith("<!DOCTYPE html>").And.Contain("<div>清單</div>").And.Contain("Content-Security-Policy");
    }

    [Fact]
    public void Repair_Splits_Glued_Node_Definitions_Onto_Separate_Lines()
    {
        var src = "flowchart LR\n  UC13([\"稽核\"]) UC14([\"變更\"])\n  A[登入] B[驗證] C{判斷}";
        ArtifactRules.RepairMermaid(src).Should().Be("flowchart LR\n  UC13([\"稽核\"])\n  UC14([\"變更\"])\n  A[登入]\n  B[驗證]\n  C{判斷}");
    }

    [Fact]
    public void Repair_Leaves_Valid_Edges_And_Quoted_Text_Alone()
    {
        var src = "flowchart TD\n  A[\"含 ] B[x 的文字\"] --> B[\"結束\"]\n  subgraph SYS[\"系統\"]\n    U1 --- UC1([\"建立\"])\n  end";
        ArtifactRules.RepairMermaid(src).Should().Be(src);
    }

    [Fact]
    public void Repair_Quotes_Unquoted_Labels_That_Contain_Brackets()
    {
        ArtifactRules.RepairMermaid("flowchart TD\n  A[需求變更(含版本)] --> B([審核(主管)])")
            .Should().Be("flowchart TD\n  A[\"需求變更(含版本)\"] --> B([\"審核(主管)\"])");
    }

    [Fact]
    public void Repair_Normalizes_FullWidth_Arrows()
    {
        ArtifactRules.RepairMermaid("graph TD\n  A－－＞B\n  C＝＝＞D").Should().Be("graph TD\n  A-->B\n  C==>D");
    }

    [Theory]
    [InlineData("sequenceDiagram\n  A->>B: hi (x) C[y] D[z]")]
    [InlineData("erDiagram\n  A ||--o{ B : has")]
    public void Repair_Does_Not_Touch_Other_Diagram_Types(string src) => ArtifactRules.RepairMermaid(src).Should().Be(src);
}
