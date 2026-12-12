using System.Reflection;
using BOCCHI.Common.Config.Fields;
using BOCCHI.Common.Ipc.GatherBuddy;
using BOCCHI.Common.Ipc.Knightshopper;
using BOCCHI.Common.Services.PluginInstall;
using BOCCHI.Common.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Plugin;
using Ocelot.Config.Renderers;
using Ocelot.Ipc.BossMod;
using Ocelot.Ipc.MappingTheRealm;
using Ocelot.Ipc.RotationSolverReborn;
using Ocelot.Ipc.VNavmesh;
using Ocelot.Services.PluginStatus;
using Ocelot.Services.Translation;

namespace BOCCHI.Common.Config.Renderers;

public sealed class PluginDependencyStatusRenderer(
    IDalamudPluginInterface plugin,
    IPluginStatus pluginStatus,
    IVNavmeshIpc vnav,
    IBossModIpc bossMod,
    IMappingTheRealmIpc mtr,
    IKnightshopperIpc knightshopper,
    IGatherBuddyIpc gatherBuddy,
    IRotationSolverRebornIpc rsr,
    AutomatorConfig automator,
    ShoppingConfig shopping,
    DependencyPluginInstaller installer
) : IFieldRenderer<PluginDependencyStatusAttribute>
{
    private const string StatusKey = "config.dependencies.fields.status";

    public bool Render(object target, PropertyInfo prop, PluginDependencyStatusAttribute attr, Type owner, ITranslator translator)
    {
        BocchiUi.MutedWrapped(T(translator, "intro"));
        ImGui.Spacing();

        BocchiUi.SectionTitle(T(translator, "required"));
        ImGui.Spacing();
        Draw(T(translator, "vnavmesh_name"), DependencyPlugins.VNavmesh, translator, VnavStatus);
        Draw("MappingTheRealm", DependencyPlugins.MappingTheRealm, translator, (_, t) => IpcStatus(mtr.IsAvailable, t));

        ImGui.Spacing();
        BocchiUi.SectionTitle(T(translator, "shopping"));
        ImGui.Spacing();
        BocchiUi.MutedWrapped(T(translator, "shopping_intro"));
        ImGui.Spacing();
        DrawRow(
            "GatherBuddy Reborn",
            GatherBuddyStatus(translator),
            translator,
            !shopping.UsesKnightshopper,
            DependencyPlugins.GatherBuddyReborn);
        Draw(
            "Knightshopper",
            DependencyPlugins.Knightshopper,
            translator,
            (_, t) => IpcStatus(knightshopper.IsAvailable, t),
            shopping.UsesKnightshopper);

        ImGui.Spacing();
        BocchiUi.SectionTitle(T(translator, "optional"));
        ImGui.Spacing();
        if (automator.CombatAutorotation.UsesCombatAutomation())
        {
            BocchiUi.MutedWrapped(string.Format(T(translator, "using"), CombatAutorotationDisplay.Label(translator, automator.CombatAutorotation)));
        }

        BocchiUi.MutedWrapped(OptionalIntro(translator));
        ImGui.Spacing();

        Draw("Wrath Combo", DependencyPlugins.WrathCombo, translator, inUse: InUse("WrathCombo"));
        if (ShouldShowOptional(CombatPluginPresence.RotationSolver, InUse(CombatPluginPresence.RotationSolver)))
        {
            Draw(
                "Rotation Solver Reborn",
                DependencyPlugins.RotationSolverReborn,
                translator,
                RsrIpcIfReachable,
                InUse(CombatPluginPresence.RotationSolver));
        }

        Draw("BossMod", DependencyPlugins.BossMod, translator, BossModIpcIfLoaded, InUse("BossMod"));
        if (ShouldShowOptional("BossModReborn", InUse("BossModReborn")))
        {
            Draw("BossMod Reborn", DependencyPlugins.BossModReborn, translator, BossModIpcIfLoaded, InUse("BossModReborn"));
        }

        return false;
    }

    private string OptionalIntro(ITranslator translator)
    {
        bool rsr = IsShown(CombatPluginPresence.RotationSolver);
        bool bmr = IsShown("BossModReborn");
        string key = (rsr, bmr) switch
        {
            (true, true) => "optional_intro_rsr_bmr",
            (true, false) => "optional_intro_rsr",
            (false, true) => "optional_intro_bmr",
            _ => "optional_intro",
        };
        return T(translator, key);
    }

    // RSR / BossMod Reborn are alternate forks: hidden unless installed or already selected.
    private bool ShouldShowOptional(string internalName, bool inUse) =>
        inUse || IsInstalled(internalName);

    private bool IsInstalled(string internalName) =>
        pluginStatus.IsInstalled(internalName)
        || (internalName == CombatPluginPresence.RotationSolver && rsr.IsAvailable);

    // Upstream's IsShown, but counting installed (not only loaded) plugins like ShouldShowOptional.
    private bool IsShown(string internalName) =>
        IsInstalled(internalName)
        || automator.CombatAutorotation switch
        {
            CombatAutorotation.RotationSolverReborn => internalName == CombatPluginPresence.RotationSolver,
            CombatAutorotation.BossModReborn => internalName == "BossModReborn",
            _ => false,
        };

    private bool InUse(string internalName) => automator.CombatAutorotation switch
    {
        CombatAutorotation.WrathCombo => internalName == "WrathCombo"
            || ((internalName is "BossMod" or "BossModReborn") && IsShown(internalName)),
        CombatAutorotation.RotationSolverReborn =>
            internalName == CombatPluginPresence.RotationSolver
            || ((internalName is "BossMod" or "BossModReborn") && IsShown(internalName)),
        CombatAutorotation.BossMod => internalName == "BossMod",
        CombatAutorotation.BossModReborn => internalName == "BossModReborn",
        _ => false,
    };

    private (string Label, bool Ok, bool Pending) VnavStatus(string _, ITranslator translator)
    {
        if (!vnav.IsAvailable())
        {
            return (T(translator, "not_working"), false, false);
        }

        return vnav.IsNavmeshReady()
            ? (T(translator, "ready"), true, false)
            : (T(translator, "map_loading"), true, true);
    }

    private (string Label, bool Ok, bool Pending) RsrIpcIfReachable(string _, ITranslator translator) =>
        IpcStatus(rsr.IsAvailable, translator);

    private (string Label, bool Ok, bool Pending) BossModIpcIfLoaded(string _, ITranslator translator) =>
        IpcStatus(bossMod.IsAvailable, translator);

    private static (string Label, bool Ok, bool Pending) IpcStatus(bool available, ITranslator translator) =>
        available
            ? (T(translator, "ready"), true, false)
            : (T(translator, "not_working"), false, false);

    private void Draw(
        string displayName,
        DependencyPlugin dependency,
        ITranslator translator,
        Func<string, ITranslator, (string Label, bool Ok, bool Pending)>? ipc = null,
        bool inUse = false)
    {
        DrawRow(displayName, ResolveStatus(dependency.InstallName, translator, ipc), translator, inUse, dependency);
    }

    private void DrawRow(
        string displayName,
        (string Label, bool Ok, bool Pending) status,
        ITranslator translator,
        bool inUse,
        DependencyPlugin dependency)
    {
        var (label, ok, pending) = status;
        if (inUse && ok)
        {
            label = $"{label} · {T(translator, "in_use")}";
        }

        ImGui.TextUnformatted(displayName);
        ImGui.SameLine(280f);
        BocchiUi.DrawStatusChip(label, StatusKind(ok, pending));

        if (!ok)
        {
            DrawActions(dependency, translator);
        }
    }

    /// <summary>
    ///     Missing plugin: add its repository and/or install it. Installed but disabled: open the
    ///     installer. A loaded plugin that is still not ready (outdated IPC, map loading) gets nothing.
    /// </summary>
    private void DrawActions(DependencyPlugin dependency, ITranslator translator)
    {
        if (dependency.InternalNames.Any(pluginStatus.IsLoaded)
            || (dependency.InstallName == CombatPluginPresence.RotationSolver && rsr.IsAvailable))
        {
            return;
        }

        ImGui.PushID($"dependency_{dependency.InstallName}");
        if (dependency.InternalNames.Any(pluginStatus.IsInstalled))
        {
            ImGui.SameLine();
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Plug, T(translator, "open_installer")))
            {
                installer.OpenInstaller(dependency);
            }

            ImGui.PopID();
            return;
        }

        bool busy = installer.IsInstalling(dependency);
        ImGui.BeginDisabled(busy);
        if (!installer.IsRepositoryAdded(dependency))
        {
            ImGui.SameLine();
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Plus, T(translator, "add_repo")))
            {
                installer.AddRepository(dependency, translator);
            }

            Tooltip(translator.T($"{StatusKey}.add_repo_tooltip", ("url", dependency.PrimaryRepositoryUrl)));
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButtonWithText(
                FontAwesomeIcon.Download,
                T(translator, busy ? "installing" : "install")))
        {
            installer.Install(dependency, translator);
        }

        ImGui.EndDisabled();
        Tooltip(translator.T($"{StatusKey}.install_tooltip", ("plugin", dependency.DisplayName)));
        ImGui.PopID();
    }

    private static void Tooltip(string text)
    {
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(text);
        }
    }

    private (string Label, bool Ok, bool Pending) ResolveStatus(
        string internalName,
        ITranslator translator,
        Func<string, ITranslator, (string Label, bool Ok, bool Pending)>? ipc)
    {
        bool loaded = pluginStatus.IsLoaded(internalName);
        bool rsrReachable = internalName == CombatPluginPresence.RotationSolver && rsr.IsAvailable;
        if (!loaded && !rsrReachable)
        {
            if (plugin.InstalledPlugins.Any(p => p.InternalName == internalName))
            {
                return (T(translator, "not_enabled"), false, false);
            }

            return (T(translator, "not_installed"), false, false);
        }

        if (ipc == null)
        {
            return (T(translator, "ready"), true, false);
        }

        return ipc.Invoke(internalName, translator);
    }

    /// <summary>
    ///     GBR ships under more than one InternalName, and a loaded build can still predate the
    ///     vendor-list IPC — so IPC reachability decides Ready, not the plugin being loaded.
    /// </summary>
    private (string Label, bool Ok, bool Pending) GatherBuddyStatus(ITranslator translator)
    {
        if (gatherBuddy.IsAvailable)
        {
            return (T(translator, "ready"), true, false);
        }

        IReadOnlyList<string> names = DependencyPlugins.GatherBuddyReborn.InternalNames;
        if (names.Any(pluginStatus.IsLoaded))
        {
            return gatherBuddy.Version > 0
                ? (T(translator, "outdated"), false, true)
                : (T(translator, "not_working"), false, false);
        }

        return plugin.InstalledPlugins.Any(p => names.Contains(p.InternalName))
            ? (T(translator, "not_enabled"), false, false)
            : (T(translator, "not_installed"), false, false);
    }

    private static BocchiUi.StatusChipKind StatusKind(bool ok, bool pending) =>
        pending ? BocchiUi.StatusChipKind.Warn : ok ? BocchiUi.StatusChipKind.Ok : BocchiUi.StatusChipKind.Muted;

    private static string T(ITranslator translator, string field) =>
        translator.T($"{StatusKey}.{field}");
}
