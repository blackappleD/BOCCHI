using System.Numerics;
using BOCCHI.Common.Config;
using BOCCHI.Common.Data.Zones;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using ECommons;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using Ocelot.Ipc.MappingTheRealm;
using Ocelot.Lifecycle;
using Ocelot.Services.Logger;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace BOCCHI.Services;

public sealed class OccultCrescentReentry(
    AutomatorConfig config,
    IClientState client,
    ICondition conditions,
    IObjectTable objects,
    IGameGui gui,
    IDataManager data,
    ISeStringEvaluator evaluator,
    IMappingTheRealmIpc mtr,
    ILogger<OccultCrescentReentry> logger
) : IOnUpdate, IOnStop
{
    private const uint PhantomVillage = 1278;
    private const uint AttendantId = 1053611;
    private static readonly Vector3 Entrance = new(-77.96f, 5f, -15.40f);

    private enum Step { Approach, TravelToVillage, SelectIsland, Confirm, WaitForDuty, Departing }

    private Step step;
    private ReentryIsland? immediate;
    private bool pauseAutoThisVisit;
    private ReentryDialog? dialog;
    private long nextUpdate;
    private long retryAfter;
    private CancellationTokenSource? walking;
    private Task? route;

    public bool InPhantomVillage => client.TerritoryType == PhantomVillage;

    public bool EnteringNow => immediate.HasValue;

    public bool Traveling => step == Step.TravelToVillage;

    public bool TravelFailed { get; private set; }

    public bool NeedsNavigation { get; private set; }

    public bool EntryUnavailable { get; private set; }

    private bool BetweenAreas => conditions[ConditionFlag.BetweenAreas] || conditions[ConditionFlag.BetweenAreas51];

    private bool InQueueOrDuty => conditions[ConditionFlag.InDutyQueue] || conditions[ConditionFlag.WaitingForDuty]
        || conditions[ConditionFlag.WaitingForDutyFinder] || conditions[ConditionFlag.BoundByDuty]
        || conditions[ConditionFlag.BoundByDuty56] || conditions[ConditionFlag.BoundByDuty95];

    public bool CanEnterNow => !EnteringNow && client.IsLoggedIn && !BetweenAreas && !InQueueOrDuty
        && client.TerritoryType is not (0 or (uint)ZoneId.SouthHorn or (uint)ZoneId.NorthHorn)
        && objects.LocalPlayer is { IsDead: false } && !conditions[ConditionFlag.InCombat]
        && !conditions[ConditionFlag.WatchingCutscene] && !conditions[ConditionFlag.WatchingCutscene78]
        && Enum.IsDefined(config.ReentryIsland) && (InPhantomVillage || mtr.IsAvailable);

    public void EnterNow()
    {
        if (!CanEnterNow)
        {
            return;
        }

        if (!InPhantomVillage || dialog?.Island != config.ReentryIsland)
        {
            Reset();
        }
        TravelFailed = pauseAutoThisVisit = false;
        immediate = config.ReentryIsland;
        if (InPhantomVillage)
        {
            // Keep any in-progress automatic dialog or local walk.
            return;
        }

        try
        {
            step = Step.TravelToVillage;
            walking = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            route = mtr.PathToInteractable(PhantomVillage, Entrance, AttendantId, 2.5f, walking.Token,
                new MovementOptions { StayInZone = false, QueueIfBusy = true });
        }
        catch (Exception ex)
        {
            FailTravel(ex);
        }
    }

    public void Cancel()
    {
        // Cancelling in the village must not restart the same dialog on the next frame.
        pauseAutoThisVisit = config.ReenterAfterDuty && InPhantomVillage;
        Reset();
    }

    public void Update()
    {
        if (pauseAutoThisVisit && (!config.ReenterAfterDuty || !InPhantomVillage))
        {
            pauseAutoThisVisit = false;
        }

        if (!EnteringNow && !config.ReenterAfterDuty && dialog == null && !TravelFailed)
        {
            return;
        }

        if (Traveling && BetweenAreas)
        {
            return;
        }

        if (!client.IsLoggedIn || client.TerritoryType is (uint)ZoneId.SouthHorn or (uint)ZoneId.NorthHorn)
        {
            if (EnteringNow || dialog != null || TravelFailed)
            {
                Reset();
            }
            return;
        }

        if (Traveling)
        {
            UpdateTravel();
            return;
        }

        ReentryIsland island = immediate ?? config.ReentryIsland;
        if (!InPhantomVillage || !Enum.IsDefined(island) || (!EnteringNow && (!config.ReenterAfterDuty || pauseAutoThisVisit)))
        {
            if (EnteringNow || dialog != null)
            {
                Reset();
            }
            return;
        }

        if (BetweenAreas || objects.LocalPlayer is not { } player)
        {
            return;
        }

        long now = Environment.TickCount64;
        if (dialog != null && dialog.Island != island)
        {
            Reset();
        }

        if (now < nextUpdate)
        {
            return;
        }

        nextUpdate = now + 250;
        try
        {
            if (dialog == null)
            {
                TravelFailed = false;
                dialog = ReentryDialog.Load(island, data, evaluator);
                nextUpdate = now + 2000;
                return;
            }

            if (!GenericHelpers.IsScreenReady() || player.IsDead || conditions[ConditionFlag.InCombat]
                || conditions[ConditionFlag.WatchingCutscene] || conditions[ConditionFlag.WatchingCutscene78])
            {
                StopWalking();
                return;
            }

            Tick(dialog, player.Position, now);
        }
        catch (Exception ex)
        {
            logger.Warning(ex, "Could not enter {Island} from the Phantom Village", island);
            bool manual = EnteringNow;
            Reset();
            TravelFailed = manual;
            nextUpdate = now + 30000;
        }
    }

    public void OnStop() => Reset();

    private void UpdateTravel()
    {
        // MappingTheRealm owns the whole trip, including intermediate teleports.
        if (!mtr.IsAvailable || route == null)
        {
            FailTravel(null);
            return;
        }
        if (!route.IsCompleted)
        {
            return;
        }
        if (!InPhantomVillage || route.IsCanceled)
        {
            FailTravel(route.Exception?.GetBaseException());
            return;
        }

        // If only the final approach failed, use the same local walk as automatic re-entry.
        if (route.Exception is { } error)
        {
            logger.Warning(error.GetBaseException(), "Reached the Phantom Village, retrying the approach on foot");
        }
        StopWalking();
        step = Step.Approach;
    }

    private unsafe void Tick(ReentryDialog target, Vector3 player, long now)
    {
        AddonContentsFinderConfirm* ready = gui.GetAddonByName<AddonContentsFinderConfirm>("ContentsFinderConfirm");
        if (ready != null && ready->IsVisible)
        {
            StopWalking();
            if (step != Step.WaitForDuty || !ready->IsReady || ready->CommenceButton == null || !ready->CommenceButton->IsEnabled)
            {
                return;
            }

            string? title = ready->AtkValuesCount > 1 ? ready->AtkValues[1].GetValueAsString() : null;
            if (target.IsSelectedDuty(ContentsFinder.Instance()->QueueInfo.PoppedQueueEntry, title))
            {
                new AddonMaster.ContentsFinderConfirm(ready).Commence();
                immediate = null;
                step = Step.Departing;
                retryAfter = now + 15000;
                logger.Info("Commencing {Island}", target.Island);
            }
            return;
        }

        if (InQueueOrDuty)
        {
            StopWalking();
            return;
        }

        AddonSelectString* menu = gui.GetAddonByName<AddonSelectString>("SelectString");
        if (menu != null && menu->IsVisible)
        {
            StopWalking();
            // The player may have opened the attendant's menu before enabling re-entry.
            if (step == Step.Approach && Vector3.Distance(player, Entrance) <= 4f)
            {
                step = Step.SelectIsland;
                retryAfter = now + 3000;
            }
            if (menu->IsReady && step is Step.SelectIsland or Step.Confirm)
            {
                Select(menu, target, now);
            }
            return;
        }

        EntryUnavailable = false;
        if (GenericHelpers.IsOccupied() || conditions[ConditionFlag.Casting])
        {
            StopWalking();
            return;
        }

        // Give the game time to open the next dialog or register the queue before retrying.
        if (now < retryAfter)
        {
            return;
        }

        step = Step.Approach;
        IGameObject? npc = objects.FirstOrDefault(obj =>
            obj is { ObjectKind: ObjectKind.EventNpc, BaseId: AttendantId, IsTargetable: true });
        Vector3 destination = npc?.Position ?? Entrance;
        if (Vector3.Distance(player, destination) > 3.5f)
        {
            WalkTo(destination, now);
            return;
        }

        StopWalking();
        if (npc == null || DismountAssist.TryDismount(conditions))
        {
            return;
        }

        TargetSystem.Instance()->InteractWithObject((GameObject*)npc.Address, false);
        step = Step.SelectIsland;
        retryAfter = now + 3000;
    }

    private unsafe void Select(AddonSelectString* menu, ReentryDialog target, long now)
    {
        AddonMaster.SelectString selection = new(menu);
        if (selection.EntryCount <= 0 || selection.ListComponent == null || menu->GetTextNodeById(2) == null)
        {
            return;
        }

        var entries = selection.Entries;
        string[] texts = entries.Select(entry => entry.Text).ToArray();
        bool confirm = step == Step.Confirm;
        int index = confirm ? target.FindConfirmation(selection.Text, texts) : target.FindMenuEntry(selection.Text, texts);
        if (index < 0 || index >= selection.ListComponent->GetItemCount() || selection.ListComponent->GetItemDisabledState(index))
        {
            if (!EntryUnavailable && now >= retryAfter)
            {
                EntryUnavailable = true;
                logger.Warning("No enabled {Step} option for {Island} in the attendant's dialog", step, target.Island);
            }
            return;
        }

        entries[index].Select();
        EntryUnavailable = false;
        step = confirm ? Step.WaitForDuty : Step.Confirm;
        nextUpdate = now + 500;
        retryAfter = now + (confirm ? 15000 : 5000);
        logger.Debug("Selected {Entry} for {Island}", texts[index], target.Island);
    }

    private void WalkTo(Vector3 destination, long now)
    {
        if (route is { IsCompleted: false })
        {
            return;
        }
        if (route != null)
        {
            if (EnteringNow && !route.IsCompletedSuccessfully)
            {
                FailTravel(route.Exception?.GetBaseException());
                return;
            }
            if (route.Exception is { } error)
            {
                logger.Warning(error.GetBaseException(), "Could not reach the Phantom Village attendant");
            }
            StopWalking();
            retryAfter = now + 5000;
            return;
        }

        NeedsNavigation = !mtr.IsAvailable;
        if (NeedsNavigation || !mtr.IsMeshReady() || mtr.IsPathing())
        {
            return;
        }

        // The island zone provider returns territory 0 outside the two horns.
        walking = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        route = mtr.PathToArea(PhantomVillage, destination, 2.5f, true, walking.Token,
            MovementOptions.OnFoot with { StayInZone = true });
    }

    private void FailTravel(Exception? error)
    {
        logger.Warning(error, "Could not reach the Phantom Village attendant");
        Cancel();
        TravelFailed = true;
    }

    private void StopWalking()
    {
        walking?.Cancel();
        walking?.Dispose();
        walking = null;
        route = null;
        NeedsNavigation = false;
    }

    private void Reset()
    {
        StopWalking();
        immediate = null;
        TravelFailed = false;
        dialog = null;
        EntryUnavailable = false;
        step = Step.Approach;
        nextUpdate = retryAfter = 0;
    }
}
