using Ocelot.Config.Renderers.Enum;
using Ocelot.Extensions;
using Ocelot.Services.Translation;

namespace BOCCHI.Common.Config;

// ContentFinderCondition IDs. The Forked Tower queue shares North Horn's territory.
public enum ReentryIsland
{
    SouthHorn = 1018,
    NorthHorn = 1093,
}

public sealed class ReentryIslandDisplay(ITranslator<ReentryIslandDisplay> translator) : IEnumDisplay<ReentryIsland>
{
    public string Display(ReentryIsland value) =>
        translator.T($"config.automator.fields.reentry_island.options.{value.ToString().ToSnakeCase()}");
}
