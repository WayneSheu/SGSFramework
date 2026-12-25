using FluentAssertions;
using SGSFramework.ModulePlugin.Systems.Module.Loaders;
using Xunit;

namespace SGSFramework.Identity.Tests;

/// <summary>部署模組後自行重新啟動：須以相同的參數與工作目錄啟動</summary>
public sealed class ApplicationSelfRelaunchTests
{
    [Theory]
    [InlineData(@"C:\app\PhysLIMS.API.exe", new[] { "--urls", "https://localhost:7253" })]
    [InlineData(@"C:\dotnet\dotnet.exe", new[] { @"C:\my app\PhysLIMS.API.dll", "--urls", "https://localhost:7253" })]
    public void 沿用原本的參數_以dotnet執行時補上主組件(string processPath, string[] expected)
    {
        var info = ApplicationSelfRelaunch.CreateStartInfo(
            processPath, [@"C:\my app\PhysLIMS.API.dll", "--urls", "https://localhost:7253"], @"C:\work")!;

        info.FileName.Should().Be(processPath);
        info.WorkingDirectory.Should().Be(@"C:\work");
        info.ArgumentList.Should().Equal(expected);
    }

    [Fact]
    public void 未要求重新啟動_正常結束時不啟動新程序() =>
        ApplicationSelfRelaunch.StartIfRequested().Should().BeFalse();
}
