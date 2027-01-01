using BOCCHI.Automator.Services;
using BOCCHI.Common.Config;
using BOCCHI.Common.Data.Zones;
using BOCCHI.Common.Services;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using Ocelot.Lifecycle;
using Ocelot.Services.PlayerState;

namespace BOCCHI.Services;

public sealed class IllegalModeAutoStart(
    AutomatorConfig config,
    IDutyState duty,
    IPlayer player,
    IAutomationModeGuard modes,
    IAutomator automator
) : IOnTerritoryChanged, IOnUpdate
{
    private ReentryIsland? pending;

    public void OnTerritoryChanged(uint territory)
    {
        pending = !config.AutoStartIllegalMode ? null : territory switch
        {
            (uint)ZoneId.SouthHorn => ReentryIsland.SouthHorn,
            (uint)ZoneId.NorthHorn => ReentryIsland.NorthHorn,
            _ => null,
        };
    }

    public void Update()
    {
        if (pending is not { } island)
        {
            return;
        }

        if (!config.AutoStartIllegalMode || modes.HasRunningMode)
        {
            pending = null;
            return;
        }

        if (player.IsBetweenAreas() || player.PlayerCharacter is not { IsTargetable: true, IsDead: false }
            || player.Conditions[ConditionFlag.WatchingCutscene] || player.Conditions[ConditionFlag.WatchingCutscene78]
            || player.Conditions[ConditionFlag.OccupiedInCutSceneEvent])
        {
            return;
        }

        uint dutyId = duty.ContentFinderCondition.RowId;
        if (dutyId == 0)
        {
            return;
        }

        // Consume the entry even if startup is blocked or the player stops the mode afterwards.
        pending = null;
        if (dutyId == (uint)island)
        {
            automator.Toggle();
        }
    }
}
