using FluentAssertions;
using SGS.Modules.MTG.Application.Rules;
using Xunit;

namespace SGS.Modules.MTG.Tests;

public class MeetingAccessRulesTests
{
    private static readonly Guid P1 = Guid.NewGuid();
    private static readonly Guid P2 = Guid.NewGuid();

    [Fact]
    public void Meeting_without_project_is_always_visible() =>
        MeetingAccessRules.IsVisible(null, new HashSet<Guid>(), projectsAvailable: true).Should().BeTrue();

    [Fact]
    public void Project_member_can_see_the_meeting() =>
        MeetingAccessRules.IsVisible(P1, new HashSet<Guid> { P1 }, true).Should().BeTrue();

    [Fact]
    public void Non_member_cannot_see_a_project_meeting() =>
        MeetingAccessRules.IsVisible(P1, new HashSet<Guid> { P2 }, true).Should().BeFalse();

    [Fact]
    public void Empty_visible_set_hides_project_meetings() =>
        MeetingAccessRules.IsVisible(P1, new HashSet<Guid>(), true).Should().BeFalse();

    [Fact]
    public void Without_pms_installed_nothing_is_hidden() =>
        MeetingAccessRules.IsVisible(P1, new HashSet<Guid>(), projectsAvailable: false).Should().BeTrue();
}
