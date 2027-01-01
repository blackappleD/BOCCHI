using BOCCHI.Automator.Services;
using BOCCHI.Buff.Services;
using BOCCHI.Common.Config;
using BOCCHI.MobFarmer.Services;
using BOCCHI.Services;
using BOCCHI.Services.Shopping;
using BOCCHI.Treasure.Services;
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
        AutomatorConfig config = new() { ReenterAfterDuty = reenter, AutoStartIllegalMode = start };
        IConfigSaver saver = StandIn.For<IConfigSaver>();
        AutomationModeGuard guard = new(
            () => StandIn.For<IAutomator>(), () => StandIn.For<IPotsTreasureMode>(),
            () => StandIn.For<IMobFarmer>(), () => StandIn.For<ITreasureHunter>(),
            () => StandIn.For<ICarrotHunter>(), config, StandIn.For<IBuffRunner>(),
            StandIn.For<IPathfinder>(), StandIn.For<IMappingTheRealmIpc>(), null!,
            StandIn.For<IChainManager>(), StandIn.For<IChatGui>(), new UIConfig(),
            StandIn.For<ITranslator<MainWindow>>(s => s.Answers("T", "stopped")), () => StandIn.For<IShoppingService>(), saver);

        guard.EmergencyStop();

        Assert.False(config.ReenterAfterDuty);
        Assert.False(config.AutoStartIllegalMode);
        Assert.Equal(["Save"], ((StandIn)(object)saver).Calls);
    }
}
