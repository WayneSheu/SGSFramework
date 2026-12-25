using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using SGSFramework.AuthTokenBucket.Abstractions;
using SGSFramework.AuthTokenBucket.Configurations;
using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.Core.Abstractions.Adapters;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.Abstractions.Identities;
using SGSFramework.Core.Abstractions.Logings;
using SGSFramework.Core.Abstractions.Notifications;
using SGSFramework.Core.Abstractions.Transactions;
using SGSFramework.Core.HttpAuditProviders;
using SGSFramework.Identity.DTOs;
using SGSFramework.Identity.DTOs.Users;
using SGSFramework.Identity.Services;
using Xunit;

namespace SGSFramework.Identity.Tests;

/// <summary>
/// 忘記密碼 / 憑記號重設密碼 / 變更密碼 / 管理者解鎖 的服務層行為測試
/// </summary>
public sealed class UserManagementServicePasswordTests
{
    private const string AllowedOrigin = "https://app.example.com";
    private const string Attacker = "https://evil.example.net";

    private readonly UserManager<ApplicationUser> _users;
    private readonly IMailSender _mail = Substitute.For<IMailSender>();
    private readonly ITokenStorageProvider _storage = Substitute.For<ITokenStorageProvider>();
    private readonly UserManagementService _sut;
    private MailRequest? _sentMail;

    public UserManagementServicePasswordTests()
    {
        _users = Substitute.For<UserManager<ApplicationUser>>(
            Substitute.For<IUserStore<ApplicationUser>>(), null, null, null, null, null, null, null, null);
        var roles = Substitute.For<RoleManager<ApplicationRole>>(
            Substitute.For<IRoleStore<ApplicationRole>>(), null, null, null, null);

        var engine = new TokenBucketEngine<ApplicationUser>(
            _storage, _users, Substitute.For<ITokenManager>(), Substitute.For<IPermissionResolver>(),
            Microsoft.Extensions.Options.Options.Create(new AuthTokenBucketOptions()), NullLogger<TokenBucketEngine<ApplicationUser>>.Instance,
            Substitute.For<ISecurityLogger>(), Substitute.For<IAuditProvider>(), new MemoryCache(new MemoryCacheOptions()), TimeProvider.System);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["CorsSettings:AllowedOrigins:0"] = AllowedOrigin })
            .Build();

        _mail.SendAsync(Arg.Do<MailRequest>(r => _sentMail = r), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);

        _sut = new UserManagementService(
            _users, roles, Substitute.For<IOrganizationIntegrationService>(),
            NullLogger<UserManagementService<ApplicationUser, ApplicationRole, Guid>>.Instance,
            engine, Substitute.For<ISecurityLogger>(), Substitute.For<IUnitOfWork>(), Substitute.For<IRoleAuditService>(),
            Substitute.For<IPermissionChangeNotifier>(), Substitute.For<IUserMemberScope>(), _mail, config);

        _users.UpdateAsync(Arg.Any<ApplicationUser>()).Returns(IdentityResult.Success);
        _users.SetLockoutEndDateAsync(Arg.Any<ApplicationUser>(), Arg.Any<DateTimeOffset?>()).Returns(IdentityResult.Success);
        _users.ResetAccessFailedCountAsync(Arg.Any<ApplicationUser>()).Returns(IdentityResult.Success);
    }

    private static ApplicationUser NewUser(UserStatus status = UserStatus.Active) => new()
    {
        Id = Guid.NewGuid(),
        UserName = "alice",
        Email = "alice@example.com",
        FullName = "Alice",
        Status = status
    };

    private ApplicationUser GivenConfirmedUser(UserStatus status = UserStatus.Active)
    {
        var user = NewUser(status);
        user.EmailConfirmed = true;
        _users.FindByEmailAsync(user.Email!).Returns(user);
        _users.FindByNameAsync(user.UserName!).Returns(user);
        _users.FindByIdAsync(user.Id.ToString()).Returns(user);
        _users.IsEmailConfirmedAsync(user).Returns(true);
        _users.GeneratePasswordResetTokenAsync(user).Returns("TOKEN+/=value");
        return user;
    }

    // ---------------- 忘記密碼 ----------------

    [Fact]
    public async Task ForgotPassword_UnknownUser_ReturnsGenericSuccess_AndSendsNothing()
    {
        var result = await _sut.ForgotPasswordAsync(new ForgotPasswordRequest { Email = "nobody@example.com", ClientOrigin = AllowedOrigin });

        result.IsSuccess.Should().BeTrue();
        result.Value.DebugResetToken.Should().BeNull();
        await _mail.DidNotReceiveWithAnyArgs().SendAsync(default!, default);
        await _users.DidNotReceiveWithAnyArgs().GeneratePasswordResetTokenAsync(default!);
    }

    [Fact]
    public async Task ForgotPassword_ValidUser_SendsMailWithResetLink_AndNeverReturnsToken()
    {
        var user = GivenConfirmedUser();

        var result = await _sut.ForgotPasswordAsync(new ForgotPasswordRequest { Email = user.Email!, ClientOrigin = AllowedOrigin });

        result.IsSuccess.Should().BeTrue();
        result.Value.DebugResetToken.Should().BeNull();
        _sentMail.Should().NotBeNull();
        _sentMail!.To.Should().ContainSingle().Which.Should().Be(user.Email);
        _sentMail.HtmlBody.Should().Contain($"{AllowedOrigin}/reset-password?email={Uri.EscapeDataString(user.Email!)}&amp;token={Uri.EscapeDataString("TOKEN+/=value")}");
    }

    [Fact]
    public async Task ForgotPassword_AcceptsUserNameAsIdentifier()
    {
        var user = GivenConfirmedUser();

        await _sut.ForgotPasswordAsync(new ForgotPasswordRequest { Email = user.UserName!, ClientOrigin = AllowedOrigin });

        _sentMail.Should().NotBeNull();
    }

    [Fact]
    public async Task ForgotPassword_OriginNotInWhitelist_FallsBackToAllowedOrigin()
    {
        var user = GivenConfirmedUser();

        await _sut.ForgotPasswordAsync(new ForgotPasswordRequest { Email = user.Email!, ClientOrigin = Attacker });

        _sentMail.Should().NotBeNull();
        _sentMail!.HtmlBody.Should().Contain(AllowedOrigin).And.NotContain(Attacker);
    }

    [Theory]
    [InlineData(UserStatus.Disabled)]
    [InlineData(UserStatus.Pending)]
    public async Task ForgotPassword_DisabledOrPending_SendsNothing(UserStatus status)
    {
        var user = GivenConfirmedUser(status);

        var result = await _sut.ForgotPasswordAsync(new ForgotPasswordRequest { Email = user.Email!, ClientOrigin = AllowedOrigin });

        result.IsSuccess.Should().BeTrue();
        await _mail.DidNotReceiveWithAnyArgs().SendAsync(default!, default);
    }

    [Fact]
    public async Task ForgotPassword_EmailNotConfirmed_StillSendsMail()
    {
        // 管理者建立的帳號 Email 預設未驗證；能收到並點擊連結即證明信箱屬於本人，故不擋信
        var user = GivenConfirmedUser();
        user.EmailConfirmed = false;

        var result = await _sut.ForgotPasswordAsync(new ForgotPasswordRequest { Email = user.Email!, ClientOrigin = AllowedOrigin });

        result.IsSuccess.Should().BeTrue();
        await _mail.Received(1).SendAsync(Arg.Any<MailRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ForgotPassword_NoEmail_SendsNothing()
    {
        var user = GivenConfirmedUser();
        user.Email = null;
        _users.FindByNameAsync(user.UserName!).Returns(user);

        await _sut.ForgotPasswordAsync(new ForgotPasswordRequest { Email = user.UserName!, ClientOrigin = AllowedOrigin });

        await _mail.DidNotReceiveWithAnyArgs().SendAsync(default!, default);
    }

    [Fact]
    public async Task ResetWithToken_Success_MarksUnconfirmedEmailAsConfirmed()
    {
        var user = GivenConfirmedUser();
        user.EmailConfirmed = false;
        _users.ResetPasswordAsync(user, "good", "Aa1!aaaa").Returns(IdentityResult.Success);
        _users.UpdateAsync(user).Returns(IdentityResult.Success);

        var result = await _sut.ResetPasswordWithTokenAsync(new ResetPasswordRequest { Email = user.Email!, Token = "good", NewPassword = "Aa1!aaaa" });

        result.IsSuccess.Should().BeTrue();
        user.EmailConfirmed.Should().BeTrue();
        await _users.Received(1).UpdateAsync(user);
    }

    [Fact]
    public async Task ResetWithToken_Success_AlreadyConfirmed_DoesNotUpdateUser()
    {
        var user = GivenConfirmedUser();
        _users.ResetPasswordAsync(user, "good", "Aa1!aaaa").Returns(IdentityResult.Success);

        await _sut.ResetPasswordWithTokenAsync(new ResetPasswordRequest { Email = user.Email!, Token = "good", NewPassword = "Aa1!aaaa" });

        await _users.DidNotReceiveWithAnyArgs().UpdateAsync(default!);
    }

    [Fact]
    public async Task ResetWithToken_ConfirmUpdateFails_StillSucceeds()
    {
        var user = GivenConfirmedUser();
        user.EmailConfirmed = false;
        _users.ResetPasswordAsync(user, "good", "Aa1!aaaa").Returns(IdentityResult.Success);
        _users.UpdateAsync(user).Returns(IdentityResult.Failed(new IdentityError { Code = "X" }));

        var result = await _sut.ResetPasswordWithTokenAsync(new ResetPasswordRequest { Email = user.Email!, Token = "good", NewPassword = "Aa1!aaaa" });

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task ForgotPassword_MailFailure_IsSwallowed_AndStillGeneric()
    {
        var user = GivenConfirmedUser();
        _mail.SendAsync(Arg.Any<MailRequest>(), Arg.Any<CancellationToken>()).ThrowsAsync(new MailNotConfiguredException("no smtp"));

        var result = await _sut.ForgotPasswordAsync(new ForgotPasswordRequest { Email = user.Email!, ClientOrigin = AllowedOrigin });

        result.IsSuccess.Should().BeTrue();
        result.Value.Message.Should().Contain("若帳號存在");
    }

    // ---------------- 憑記號重設密碼 ----------------

    [Fact]
    public async Task ResetWithToken_UnknownUser_FailsWithInvalidLink()
    {
        var result = await _sut.ResetPasswordWithTokenAsync(new ResetPasswordRequest { Email = "x@example.com", Token = "t", NewPassword = "Aa1!aaaa" });

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.ResetPassword.InvalidToken");
    }

    [Fact]
    public async Task ResetWithToken_InvalidToken_FailsWithInvalidLink_AndDoesNotUnlock()
    {
        var user = GivenConfirmedUser();
        _users.ResetPasswordAsync(user, "bad", Arg.Any<string>())
            .Returns(IdentityResult.Failed(new IdentityErrorDescriber().InvalidToken()));

        var result = await _sut.ResetPasswordWithTokenAsync(new ResetPasswordRequest { Email = user.Email!, Token = "bad", NewPassword = "Aa1!aaaa" });

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.ResetPassword.InvalidToken");
        await _users.DidNotReceiveWithAnyArgs().SetLockoutEndDateAsync(default!, default);
    }

    [Fact]
    public async Task ResetWithToken_PolicyViolation_ReportsPolicyError_NotInvalidLink()
    {
        var user = GivenConfirmedUser();
        _users.ResetPasswordAsync(user, "good", "short")
            .Returns(IdentityResult.Failed(new IdentityErrorDescriber().PasswordTooShort(8)));

        var result = await _sut.ResetPasswordWithTokenAsync(new ResetPasswordRequest { Email = user.Email!, Token = "good", NewPassword = "short" });

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.ResetPassword.Failed");
    }

    [Fact]
    public async Task ResetWithToken_Success_ClearsFailedCountAndLockout()
    {
        var user = GivenConfirmedUser();
        _users.ResetPasswordAsync(user, "good", "Aa1!aaaa").Returns(IdentityResult.Success);

        var result = await _sut.ResetPasswordWithTokenAsync(new ResetPasswordRequest { Email = user.Email!, Token = "good", NewPassword = "Aa1!aaaa" });

        result.IsSuccess.Should().BeTrue();
        await _users.Received(1).ResetAccessFailedCountAsync(user);
        await _users.Received(1).SetLockoutEndDateAsync(user, null);
    }

    [Fact]
    public async Task ResetWithToken_AdminLockedAccount_KeepsAdminLock()
    {
        var user = GivenConfirmedUser(UserStatus.Locked);
        _users.ResetPasswordAsync(user, "good", "Aa1!aaaa").Returns(IdentityResult.Success);

        var result = await _sut.ResetPasswordWithTokenAsync(new ResetPasswordRequest { Email = user.Email!, Token = "good", NewPassword = "Aa1!aaaa" });

        result.IsSuccess.Should().BeTrue();
        await _users.DidNotReceiveWithAnyArgs().SetLockoutEndDateAsync(default!, default);
    }

    [Fact]
    public async Task ResetWithToken_DisabledAccount_Fails()
    {
        var user = GivenConfirmedUser(UserStatus.Disabled);

        var result = await _sut.ResetPasswordWithTokenAsync(new ResetPasswordRequest { Email = user.Email!, Token = "good", NewPassword = "Aa1!aaaa" });

        result.IsFailure.Should().BeTrue();
        await _users.DidNotReceiveWithAnyArgs().ResetPasswordAsync(default!, default!, default!);
    }

    // ---------------- 變更密碼 ----------------

    [Fact]
    public async Task ChangePassword_SameAsCurrent_Fails_WithoutCallingIdentity()
    {
        var user = GivenConfirmedUser();

        var result = await _sut.ChangePasswordAsync(user.Id, new ChangePasswordRequest { CurrentPassword = "Aa1!aaaa", NewPassword = "Aa1!aaaa" });

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.ChangePassword.SameAsCurrent");
        await _users.DidNotReceiveWithAnyArgs().ChangePasswordAsync(default!, default!, default!);
    }

    [Theory]
    [InlineData("", "Aa1!aaaa")]
    [InlineData("Aa1!aaaa", "")]
    public async Task ChangePassword_EmptyField_Fails(string current, string next)
    {
        var user = GivenConfirmedUser();

        var result = await _sut.ChangePasswordAsync(user.Id, new ChangePasswordRequest { CurrentPassword = current, NewPassword = next });

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.ChangePassword.InvalidRequest");
    }

    [Fact]
    public async Task ChangePassword_WrongCurrentPassword_Fails()
    {
        var user = GivenConfirmedUser();
        _users.ChangePasswordAsync(user, "wrong", "Bb2@bbbb").Returns(IdentityResult.Failed(new IdentityErrorDescriber().PasswordMismatch()));

        var result = await _sut.ChangePasswordAsync(user.Id, new ChangePasswordRequest { CurrentPassword = "wrong", NewPassword = "Bb2@bbbb" });

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.ChangePassword.Failed");
    }

    [Fact]
    public async Task ChangePassword_Success_ReturnsSuccess()
    {
        var user = GivenConfirmedUser();
        _users.ChangePasswordAsync(user, "Aa1!aaaa", "Bb2@bbbb").Returns(IdentityResult.Success);

        var result = await _sut.ChangePasswordAsync(user.Id, new ChangePasswordRequest { CurrentPassword = "Aa1!aaaa", NewPassword = "Bb2@bbbb" });

        result.IsSuccess.Should().BeTrue();
    }

    // ---------------- 管理者解鎖 ----------------

    [Fact]
    public async Task Unlock_UserNotFound_Fails()
    {
        var result = await _sut.UnlockUserAsync(Guid.NewGuid());

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.NotFound");
    }

    [Fact]
    public async Task Unlock_FailedLoginLockout_ClearsLockoutAndFailedCount_KeepsActive()
    {
        var user = GivenConfirmedUser();
        _users.IsLockedOutAsync(user).Returns(true);

        var result = await _sut.UnlockUserAsync(user.Id, Guid.NewGuid().ToString(), "忘記密碼");

        result.IsSuccess.Should().BeTrue();
        user.Status.Should().Be(UserStatus.Active);
        await _users.Received(1).SetLockoutEndDateAsync(user, null);
        await _users.Received(1).ResetAccessFailedCountAsync(user);
        await _users.Received(1).UpdateAsync(user);
    }

    [Fact]
    public async Task Unlock_StatusLocked_RestoresActive()
    {
        var user = GivenConfirmedUser(UserStatus.Locked);
        _users.IsLockedOutAsync(user).Returns(true);

        var result = await _sut.UnlockUserAsync(user.Id);

        result.IsSuccess.Should().BeTrue();
        user.Status.Should().Be(UserStatus.Active);
    }

    [Theory]
    [InlineData(UserStatus.Disabled)]
    [InlineData(UserStatus.Pending)]
    public async Task Unlock_DisabledOrPending_Fails_WithoutChanges(UserStatus status)
    {
        var user = GivenConfirmedUser(status);

        var result = await _sut.UnlockUserAsync(user.Id);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.Unlock.NotApplicable");
        user.Status.Should().Be(status);
        await _users.DidNotReceiveWithAnyArgs().UpdateAsync(default!);
    }

    [Fact]
    public async Task Unlock_NotLocked_Fails()
    {
        var user = GivenConfirmedUser();
        _users.IsLockedOutAsync(user).Returns(false);

        var result = await _sut.UnlockUserAsync(user.Id);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.Unlock.NotLocked");
    }
}
