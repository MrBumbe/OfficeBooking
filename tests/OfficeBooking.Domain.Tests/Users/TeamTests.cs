using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Users;

namespace OfficeBooking.Domain.Tests.Users;

public class TeamTests
{
    private static readonly Guid SiteId = Guid.CreateVersion7();
    private static readonly Guid ManagerId = Guid.CreateVersion7();

    [Fact]
    public void Create_TrimsTheName_AndAnEmptyNameMeansNone()
    {
        Assert.Equal("Sales", Team.Create(SiteId, ManagerId, "  Sales ").Name);
        Assert.Null(Team.Create(SiteId, ManagerId, "   ").Name);
    }

    [Fact]
    public void Create_RequiresSiteAndManager_AndLimitsTheName()
    {
        Assert.Equal("SiteId.Required", Assert.Throws<DomainValidationException>(() => Team.Create(Guid.Empty, ManagerId, null)).Code);
        Assert.Equal("GroupManager.Required", Assert.Throws<DomainValidationException>(() => Team.Create(SiteId, Guid.Empty, null)).Code);
        Assert.Equal("Name.TooLong", Assert.Throws<DomainValidationException>(() => Team.Create(SiteId, ManagerId, new string('x', Team.NameMaxLength + 1))).Code);
    }

    [Fact]
    public void RenameAndChangeManager()
    {
        var team = Team.Create(SiteId, ManagerId, "Sales");
        var other = Guid.CreateVersion7();

        team.Rename(null);
        team.ChangeManager(other);

        Assert.Null(team.Name);
        Assert.Equal(other, team.ManagerUserId);
        Assert.Throws<DomainValidationException>(() => team.ChangeManager(Guid.Empty));
    }

    [Fact]
    public void DisplayName_FallsBackToTheManager()
    {
        Assert.Equal("Sales", Team.DisplayName("Sales", "Jane Doe"));
        Assert.Equal("Team of Jane Doe", Team.DisplayName(null, "Jane Doe"));
    }

    [Fact]
    public void Members_AreAUserOrAGroup_OnTheTeamsSite()
    {
        var team = Team.Create(SiteId, ManagerId, null);
        var userId = Guid.CreateVersion7();

        var user = TeamMember.ForUser(team, userId);
        var group = TeamMember.ForGroup(team, " DOMAIN\\ob-sales ");

        Assert.Equal((team.Id, SiteId, userId, false), (user.TeamId, user.SiteId, user.UserId!.Value, user.IsGroup));
        Assert.Equal((team.Id, SiteId, "DOMAIN\\ob-sales", "OB-SALES", true), (group.TeamId, group.SiteId, group.GroupName!, group.NormalizedGroupName!, group.IsGroup));
        Assert.Null(group.UserId);
        Assert.Throws<DomainValidationException>(() => TeamMember.ForGroup(team, "bad/name"));
        Assert.Throws<DomainValidationException>(() => TeamMember.ForUser(team, Guid.Empty));
    }
}
