using BOCCHI.Automator.Services;
using BOCCHI.Common.Config;
using BOCCHI.Common.Data.Zones;
using BOCCHI.Common.Services;
using BOCCHI.Services;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Ocelot.Services.PlayerState;
using Xunit;

namespace BOCCHI.Tests;

public class IllegalModeAutoStartTests
{
    private readonly AutomatorConfig config = new() { AutoStartIllegalMode = true };
    private readonly IllegalModeAutoStart service;
    private uint dutyId;
    private bool loading;
    private bool busy;
    private int starts;

    public IllegalModeAutoStartTests()
    {
        var character = StandIn.For<IPlayerCharacter>(s => s.Answers("IsTargetable", true));
        var player = StandIn.For<IPlayer>(s => s.Answers("IsBetweenAreas", _ => loading)
            .Answers("PlayerCharacter", character).Answers("Conditions", StandIn.For<ICondition>()));
        var duty = StandIn.For<IDutyState>(s => s.Answers("ContentFinderCondition",
            _ => new RowRef<ContentFinderCondition>(null!, dutyId, null)));
        var modes = StandIn.For<IAutomationModeGuard>(s => s.Answers("HasRunningMode", _ => busy));
        var automator = StandIn.For<IAutomator>(s => s.Answers("Toggle", _ => ++starts));
        service = new(config, duty, player, modes, automator);
    }

    [Theory]
    [InlineData(ZoneId.SouthHorn, 1018u, false)]
    [InlineData(ZoneId.NorthHorn, 1093u, true)]
    public void StartsOnlyOncePerEntryAfterLoading(ZoneId zone, uint id, bool reenter)
    {
        config.ReenterAfterDuty = reenter;
        service.OnTerritoryChanged((uint)zone);
        service.Update();
        dutyId = id;
        loading = true;
        service.Update();
        Assert.Equal(0, starts);

        loading = false;
        service.Update();
        service.Update();
        Assert.Equal(1, starts);

        service.OnTerritoryChanged(1278);
        service.Update();
        Assert.Equal(1, starts);
        service.OnTerritoryChanged((uint)zone);
        service.Update();
        Assert.Equal(2, starts);
    }

    [Fact]
    public void DoesNotStartInTheTowerOrOnTheWrongIsland()
    {
        foreach (uint id in new uint[] { 1114, 1018 })
        {
            service.OnTerritoryChanged((uint)ZoneId.NorthHorn);
            dutyId = id;
            service.Update();
            dutyId = 1093;
            service.Update();
        }
        Assert.Equal(0, starts);
    }

    [Fact]
    public void EnablingMidVisitOrStoppingAnotherModeDoesNotStartAutomation()
    {
        dutyId = 1093;
        config.AutoStartIllegalMode = false;
        service.OnTerritoryChanged((uint)ZoneId.NorthHorn);
        config.AutoStartIllegalMode = true;
        service.Update();

        service.OnTerritoryChanged((uint)ZoneId.NorthHorn);
        busy = true;
        service.Update();
        busy = false;
        service.Update();
        Assert.Equal(0, starts);
    }

    [Fact]
    public void TurningOffWhileLoadingCancelsThePendingStart()
    {
        service.OnTerritoryChanged((uint)ZoneId.NorthHorn);
        config.AutoStartIllegalMode = false;
        service.Update();
        config.AutoStartIllegalMode = true;
        dutyId = 1093;
        service.Update();
        Assert.Equal(0, starts);
    }
}
