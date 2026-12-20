using FluentAssertions;
using SGS.Modules.SCH.Application.Extensions;
using SGSFramework.Core.Configurations;
using Xunit;

namespace SGS.Modules.SCH.Tests;

/// <summary>資料庫重建後 Hangfire Schema 授權會消失：啟動時以部署帳號補授權給執行期帳號。</summary>
public sealed class HangfireRuntimeGrantTests
{
    private const string Runtime = "Server=db;Database=PhysLIMSDB;User Id=app_sgs_user;Password=x;";
    private const string Deploy = "Server=db;Database=PhysLIMSDB;User Id=deploy_sgs_user;Password=y;";

    [Fact]
    public void Grants_Runtime_User_When_Deploy_Account_Differs() =>
        ServiceCollectionExtensions.RuntimeGrantee(new PersistentConnectionOptions { DefaultConnection = Runtime, MigrationConnection = Deploy })
            .Should().Be("app_sgs_user");

    [Theory]
    [InlineData(null)]                                                     // 未設定部署帳號：以執行期帳號建表，已是擁有者
    [InlineData("Server=db;Database=PhysLIMSDB;User Id=APP_SGS_USER;Password=z;")] // 同一帳號（不分大小寫）
    public void Skips_When_Runtime_Already_Owns_Schema(string? migration) =>
        ServiceCollectionExtensions.RuntimeGrantee(new PersistentConnectionOptions { DefaultConnection = Runtime, MigrationConnection = migration })
            .Should().BeNull();

    [Fact]
    public void Skips_Integrated_Security_And_Malformed_Strings()
    {
        ServiceCollectionExtensions.RuntimeGrantee(new PersistentConnectionOptions
        { DefaultConnection = "Server=db;Database=PhysLIMSDB;Integrated Security=True;", MigrationConnection = Deploy }).Should().BeNull();
        ServiceCollectionExtensions.RuntimeGrantee(new PersistentConnectionOptions
        { DefaultConnection = "not a=connection;string=;;==", MigrationConnection = Deploy }).Should().BeNull();
    }
}
