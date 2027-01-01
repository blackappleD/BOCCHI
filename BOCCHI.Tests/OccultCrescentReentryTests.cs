using System.Numerics;
using BOCCHI.Automator.Services;
using BOCCHI.Buff.Services;
using BOCCHI.Common.Config;
using BOCCHI.MobFarmer.Services;
using BOCCHI.Services;
using BOCCHI.Services.Shopping;
using BOCCHI.Treasure.Services;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Newtonsoft.Json;
using Ocelot.Chain;
using Ocelot.Config;
using Ocelot.Ipc.MappingTheRealm;
using Ocelot.Services.Pathfinding;
using Ocelot.Services.Translation;
using Ocelot.Windows;
using Xunit;

namespace BOCCHI.Tests;

public class OccultCrescentReentryTests
{
    private const string North = "蜃景幻界新月岛 北征之章";
    private const string South = "蜃景幻界新月岛 南征之章";
    private const string Tower = North + "（两歧塔 超魔之塔）";
    private const string SyncWarning = "\n\n※知见等级超过20级时，\n会自动将知见等级同步到20级。";

    private sealed class Trip
    {
        public uint Territory = 129;
        public bool LoggedIn = true;
        public bool Available = true;
        public ConditionFlag? Condition;
        public readonly TaskCompletionSource Route = new();
        public readonly List<object?[]> Calls = [];
        public readonly AutomatorConfig Config = new() { ReentryIsland = ReentryIsland.SouthHorn };
        public readonly OccultCrescentReentry Entry;

        public Trip()
        {
            var client = StandIn.For<IClientState>(s => s.Answers("TerritoryType", _ => Territory)
                .Answers("IsLoggedIn", _ => LoggedIn));
            var conditions = StandIn.For<ICondition>(s => s.Answers("get_Item", args => (ConditionFlag)args[0]! == Condition));
            var objects = StandIn.For<IObjectTable>(s => s.Answers("LocalPlayer", StandIn.For<IPlayerCharacter>()));
            var mtr = StandIn.For<IMappingTheRealmIpc>(s => s.Answers("IsAvailable", _ => Available)
                .Answers("PathToInteractable", args =>
                {
                    Calls.Add(args);
                    return Route.Task;
                }));
            Entry = new(Config, client, conditions, objects, null!, null!, null!, mtr, new QuietLog<OccultCrescentReentry>());
        }
    }

    [Fact]
    public void ImmediateEntryTravelsOnceAndHandsOffToTheVillageAfterLoading()
    {
        Trip trip = new();
        trip.Entry.Update();
        Assert.Empty(trip.Calls);
        trip.Entry.EnterNow();
        trip.Entry.EnterNow();
        object?[] call = Assert.Single(trip.Calls);
        Assert.Equal(1278u, call[0]);
        Assert.Equal(new Vector3(-77.96f, 5f, -15.40f), call[1]);
        Assert.Equal(1053611u, call[2]);
        Assert.False(Assert.IsType<MovementOptions>(call[5]).StayInZone);
        CancellationToken token = Assert.IsType<CancellationToken>(call[4]);

        trip.Condition = ConditionFlag.BetweenAreas;
        trip.Territory = 0;
        trip.Entry.Update();
        trip.Territory = 1185;
        trip.Condition = null;
        trip.Entry.Update();
        trip.Condition = ConditionFlag.BetweenAreas51;
        trip.Route.SetResult();
        trip.Entry.Update();
        Assert.False(token.IsCancellationRequested);
        Assert.True(trip.Entry.Traveling);

        trip.Territory = 1278;
        trip.Condition = null;
        trip.Entry.Update();
        Assert.False(trip.Entry.Traveling);
        Assert.True(trip.Entry.EnteringNow);
        Assert.False(trip.Config.ReenterAfterDuty);
        Assert.False(trip.Config.AutoStartIllegalMode);
        Assert.Equal(ReentryIsland.SouthHorn, trip.Config.ReentryIsland);

        trip.Territory = 1252;
        trip.Entry.Update();
        Assert.False(trip.Entry.EnteringNow);
        Assert.False(trip.Entry.CanEnterNow);
    }

    [Fact]
    public void ArrivalAllowsLocalApproachEvenIfTheLastLegFailed()
    {
        Trip trip = new();
        trip.Entry.EnterNow();
        trip.Territory = 1278;
        trip.Route.SetException(new InvalidOperationException("No path to the exact NPC position"));
        trip.Entry.Update();
        Assert.True(trip.Entry.EnteringNow);
        Assert.False(trip.Entry.Traveling);
        Assert.False(trip.Entry.TravelFailed);
        trip.Entry.Cancel();
    }

    [Fact]
    public void ReentryAloneDoesNotTravelAndTheButtonWorksLocallyWithoutMappingTheRealm()
    {
        Trip trip = new();
        trip.Config.ReenterAfterDuty = true;
        trip.Entry.Update();
        Assert.Empty(trip.Calls);
        trip.Available = false;
        trip.Entry.EnterNow();
        Assert.False(trip.Entry.EnteringNow);
        trip.Territory = 1278;
        trip.Entry.EnterNow();
        Assert.True(trip.Entry.EnteringNow);
        Assert.Empty(trip.Calls);
        trip.Entry.Cancel();
        trip.Entry.Update();
        Assert.False(trip.Entry.EnteringNow);
        Assert.True(trip.Config.ReenterAfterDuty);
    }

    [Theory]
    [InlineData(ConditionFlag.InCombat)]
    [InlineData(ConditionFlag.InDutyQueue)]
    [InlineData(ConditionFlag.BoundByDuty)]
    [InlineData(ConditionFlag.BetweenAreas)]
    public void CannotStartNavigationWhileBusy(ConditionFlag flag)
    {
        Trip trip = new() { Condition = flag };
        trip.Entry.EnterNow();
        Assert.Empty(trip.Calls);
        Assert.False(trip.Entry.EnteringNow);
    }

    [Fact]
    public void CancellingOnlyTheTripLeavesBothSettingsIntact()
    {
        Trip trip = new();
        trip.Config.ReenterAfterDuty = trip.Config.AutoStartIllegalMode = true;
        trip.Entry.EnterNow();
        trip.Entry.Cancel();
        Assert.True(Assert.IsType<CancellationToken>(Assert.Single(trip.Calls)[4]).IsCancellationRequested);
        Assert.False(trip.Entry.EnteringNow);
        Assert.True(trip.Config.ReenterAfterDuty);
        Assert.True(trip.Config.AutoStartIllegalMode);
    }

    [Fact]
    public void FailedRouteCanBeRetriedAndLogoutCancelsNavigation()
    {
        Trip trip = new();
        trip.Entry.EnterNow();
        trip.Route.SetException(new InvalidOperationException("No route"));
        trip.Entry.Update();
        Assert.False(trip.Entry.EnteringNow);
        Assert.True(trip.Entry.TravelFailed);
        Assert.True(trip.Entry.CanEnterNow);

        Trip next = new();
        next.Entry.EnterNow();
        next.LoggedIn = false;
        next.Entry.Update();
        Assert.True(Assert.IsType<CancellationToken>(Assert.Single(next.Calls)[4]).IsCancellationRequested);
        Assert.False(next.Entry.EnteringNow);
    }

    private static ReentryDialog Dialog(ReentryIsland island)
    {
        string name = island == ReentryIsland.NorthHorn ? North : South;
        string warning = island == ReentryIsland.SouthHorn ? SyncWarning : "";
        return new(island, name, "要做什么？", $"进入“{name}”", $"确定要进入“{name}”吗？{warning}", "是", "否");
    }

    [Fact]
    public void ExistingSettingsStayOffAndTheChoiceIsSaved()
    {
        AutomatorConfig config = JsonConvert.DeserializeObject<AutomatorConfig>("{}")!;
        Assert.False(config.ReenterAfterDuty);
        Assert.False(config.AutoStartIllegalMode);
        config.ReentryIsland = ReentryIsland.SouthHorn;
        config.ReenterAfterDuty = true;
        config.AutoStartIllegalMode = true;
        var saved = JsonConvert.DeserializeObject<AutomatorConfig>(JsonConvert.SerializeObject(config))!;
        Assert.True(saved.ReenterAfterDuty);
        Assert.True(saved.AutoStartIllegalMode);
        Assert.Equal(ReentryIsland.SouthHorn, saved.ReentryIsland);
    }

    [Theory]
    [InlineData(ReentryIsland.NorthHorn, 0)]
    [InlineData(ReentryIsland.SouthHorn, 2)]
    public void SelectsByFullNameEvenWhenTheMenuChanges(ReentryIsland island, int expected)
    {
        ReentryDialog dialog = Dialog(island);
        string[] choices = [$"进入“{North}”", $"进入“{Tower}”", $"进入“{South}”", "询问有关蜃景幻界新月岛", "取消"];
        Assert.Equal(expected, dialog.FindMenuEntry("要做什么？", choices));
        Assert.Equal(1, dialog.FindMenuEntry("要做什么？", [choices[1], choices[expected]]));
        Assert.Equal(-1, dialog.FindMenuEntry("要做什么？", [choices[1], "取消"]));
        Assert.Equal(-1, dialog.FindMenuEntry("其他对话", choices));
    }

    [Fact]
    public void ConfirmsOnlyTheChosenIslandIncludingTheSouthHornWarning()
    {
        ReentryDialog north = Dialog(ReentryIsland.NorthHorn);
        ReentryDialog south = Dialog(ReentryIsland.SouthHorn);
        string[] yesNo = ["是", "否"];
        Assert.Equal(0, north.FindConfirmation($"确定要进入“{North}”吗？", yesNo));
        Assert.Equal(0, south.FindConfirmation(south.Confirmation.Replace("\n", ""), yesNo));
        Assert.Equal(-1, north.FindConfirmation(south.Confirmation, yesNo));
        Assert.Equal(-1, north.FindConfirmation($"确定要进入“{Tower}”吗？", yesNo));
        Assert.Equal(-1, north.FindConfirmation("确定要离开吗？", yesNo));
        Assert.Equal(-1, north.FindConfirmation(north.Confirmation, ["否", "是"]));
    }

    [Fact]
    public void ReadyWindowCannotSubstituteAnotherQueueForTheChosenIsland()
    {
        ReentryDialog north = Dialog(ReentryIsland.NorthHorn);
        ReentryDialog south = Dialog(ReentryIsland.SouthHorn);
        Assert.True(north.IsSelectedDuty(new() { ContentType = ContentsType.Regular, Id = 1093 }, null));
        Assert.True(south.IsSelectedDuty(new() { ContentType = ContentsType.Regular, Id = 1018 }, null));
        Assert.False(north.IsSelectedDuty(new() { ContentType = ContentsType.Regular, Id = 1114 }, North));
        Assert.False(north.IsSelectedDuty(new() { ContentType = ContentsType.Roulette, Id = 1093 }, North));
        Assert.False(north.IsSelectedDuty(default, Tower));
        Assert.False(north.IsSelectedDuty(default, South));
        Assert.False(north.IsSelectedDuty(default, null));
        Assert.True(north.IsSelectedDuty(default, North));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void EmergencyStopPersistsTurningOffBothOptions(bool reenter, bool start)
    {
        Trip trip = new();
        AutomatorConfig config = trip.Config;
        config.ReenterAfterDuty = reenter;
        config.AutoStartIllegalMode = start;
        trip.Entry.EnterNow();
        IConfigSaver saver = StandIn.For<IConfigSaver>();
        AutomationModeGuard guard = new(
            () => StandIn.For<IAutomator>(), () => StandIn.For<IPotsTreasureMode>(),
            () => StandIn.For<IMobFarmer>(), () => StandIn.For<ITreasureHunter>(),
            () => StandIn.For<ICarrotHunter>(), config, StandIn.For<IBuffRunner>(),
            StandIn.For<IPathfinder>(), StandIn.For<IMappingTheRealmIpc>(), null!,
            StandIn.For<IChainManager>(), StandIn.For<IChatGui>(), new UIConfig(),
            StandIn.For<ITranslator<MainWindow>>(s => s.Answers("T", "stopped")), () => StandIn.For<IShoppingService>(), saver, trip.Entry);

        guard.EmergencyStop();

        Assert.False(trip.Entry.EnteringNow);
        Assert.True(Assert.IsType<CancellationToken>(Assert.Single(trip.Calls)[4]).IsCancellationRequested);
        Assert.False(config.ReenterAfterDuty);
        Assert.False(config.AutoStartIllegalMode);
        Assert.Equal(["Save"], ((StandIn)(object)saver).Calls);
    }
}
