using FluentAssertions;
using MiniExcelLibs;
using SGS.Modules.PMS.Application.Contracts;
using SGS.Modules.PMS.Application.Rules;
using SGS.Modules.PMS.Application.Services;
using SGS.Modules.PMS.Infrastructure.Entities;
using Xunit;

namespace SGS.Modules.PMS.Tests;

public sealed class CoopItemsExcelExporterTests
{
    private static CoopItemRowDto Row(string title, string? owner = null) => new(
        Guid.NewGuid(), Guid.NewGuid(), "C-001", "合約", "客戶", title, CoopKind.TestData, null, new DateOnly(2026, 11, 20), null, CoopStatus.Pending,
        CoopState.LateNoticeOverdue, 5, new DateOnly(2026, 11, 25), 0, true, owner, null, null, true, "AAAA");

    [Fact]
    public async Task Build_WritesRows_AndEscapesFormulaInjection()
    {
        var bytes = await CoopItemsExcelExporter.BuildAsync([Row("=HYPERLINK(\"x\")", "@王小明"), Row("正常")], DateTimeOffset.UtcNow, "tester", CancellationToken.None);

        using var stream = new MemoryStream(bytes);
        var rows = stream.Query(sheetName: "協力事項", useHeaderRow: true).Cast<IDictionary<string, object?>>().ToList();

        rows.Should().HaveCount(2);
        rows[0]["協力事項"].Should().Be("'=HYPERLINK(\"x\")");
        rows[0]["乙方負責人"].Should().Be("'@王小明");
        rows[0]["燈號"].Should().Be("逾期，通知已超時");
        rows[1]["協力事項"].Should().Be("正常");
    }

    [Fact]
    public async Task Build_EmptyList_StillProducesWorkbook()
    {
        var bytes = await CoopItemsExcelExporter.BuildAsync([], DateTimeOffset.UtcNow, "tester", CancellationToken.None);
        bytes.Should().NotBeEmpty();
    }
}
