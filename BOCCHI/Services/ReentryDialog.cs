using BOCCHI.Common.Config;
using Dalamud.Game.Text.Evaluator;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace BOCCHI.Services;

internal sealed record ReentryDialog(
    ReentryIsland Island,
    string DutyName,
    string MenuPrompt,
    string Entry,
    string Confirmation,
    string Yes,
    string No)
{
    public static ReentryDialog Load(ReentryIsland island, IDataManager data, ISeStringEvaluator evaluator)
    {
        // The attendant's menu and both confirmations are localized SelectString dialogs.
        var sheet = data.GetExcelSheet<RawRow>(name: "custom/009/CtsMkdEntrance_00929");
        string Text(uint row) => evaluator.Evaluate(
            sheet.GetRow(row).ReadStringColumn(1), [new SeStringParameter((uint)island)]).ExtractText();

        string duty = data.GetExcelSheet<ContentFinderCondition>().GetRow((uint)island).Name.ExtractText();
        return new(island, duty, Text(0), Text(1), Text(island == ReentryIsland.SouthHorn ? 6u : 7u), Text(9), Text(10));
    }

    public int FindMenuEntry(string prompt, string[] entries) =>
        Matches(prompt, MenuPrompt) && ContainsDuty(Entry)
            ? Array.FindIndex(entries, text => Matches(text, Entry))
            : -1;

    public int FindConfirmation(string prompt, string[] entries) =>
        entries.Length == 2 && ContainsDuty(Confirmation) && Matches(prompt, Confirmation)
            && Matches(entries[0], Yes) && Matches(entries[1], No) ? 0 : -1;

    public bool IsSelectedDuty(ContentsId popped, string? title)
    {
        // Some clients show the ready window before populating the queue entry.
        if (popped.ContentType != ContentsType.None)
        {
            return popped.ContentType == ContentsType.Regular && popped.Id == (uint)Island;
        }

        return popped.Id == 0 && Matches(title, DutyName);
    }

    private bool ContainsDuty(string text) =>
        !string.IsNullOrWhiteSpace(DutyName) && Compact(text).Contains(Compact(DutyName), StringComparison.OrdinalIgnoreCase);

    // Text nodes may omit the line breaks around the South Horn level sync warning.
    private static bool Matches(string? actual, string expected) =>
        !string.IsNullOrWhiteSpace(actual) && Compact(actual).Equals(Compact(expected), StringComparison.OrdinalIgnoreCase);

    private static string Compact(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
}
