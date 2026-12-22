using System;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Lumina.Excel.Sheets;

namespace ZodiacBuddy.Stages.Animus.Data;

internal static class FateMetadata
{
    internal static ushort GetPrerequisite(ushort fateId)
        => fateId switch
        {
            569 => 568,
            571 => 570,
            611 => 610,
            _ => 0,
        };

    internal static uint GetFallbackSpawnerBNpcNameId(ushort fateId)
        => fateId switch
        {
            486 => 1603,
            587 => 1332,
            610 => 1729,
            642 => 1718,
            _ => 0,
        };

    internal static string? GetFallbackSpawnerName(ushort fateId)
        => fateId switch
        {
            486 => ResolveBNpcName(1603, "House Haillenarte Guard"),
            587 => ResolveBNpcName(1332, "Storm Private"),
            610 => ResolveBNpcName(1729, "Mianne Thousandmalm"),
            642 => ResolveBNpcName(1718, "Wary Merchant"),
            _ => null,
        };

    internal static bool IsEscort(ushort fateId)
        => fateId == 642;

    internal static uint GetEscortNpcBNpcNameId(ushort fateId)
        => fateId switch
        {
            642 => 1718,
            _ => 0,
        };

    internal static string? GetEscortNpcName(ushort fateId)
        => fateId switch
        {
            642 => ResolveBNpcName(1718, "Wary Merchant"),
            _ => null,
        };

    internal static bool PrefersEventObjects(ushort fateId)
        => false;

    internal static uint GetPrimaryCombatTargetBNpcNameId(ushort fateId)
        => fateId switch
        {
            587 => 1722,
            633 => 104,
            _ => 0,
        };

    internal static string? GetPrimaryCombatTargetName(ushort fateId)
        => fateId switch
        {
            587 => ResolveBNpcName(1722, "Kobold Toolbox"),
            633 => ResolveBNpcName(104, "Ixali Swiftbeak"),
            _ => null,
        };

    internal static uint GetSecondaryCombatTargetBNpcNameId(ushort fateId)
        => fateId switch
        {
            633 => 1860,
            _ => 0,
        };

    internal static string? GetSecondaryCombatTargetName(ushort fateId)
        => fateId switch
        {
            633 => ResolveBNpcName(1860, "Airstone"),
            _ => null,
        };

    internal static MapLinkPayload GetStagingMapLink(ushort fateId, FateObjectiveDefinition target)
        => fateId switch
        {
            568 => new MapLinkPayload(138, 18, 20.0f, 19.0f),
            570 => new MapLinkPayload(138, 18, 18.0f, 22.0f),
            610 => new MapLinkPayload(152, 5, 27.0f, 21.0f),
            _ when fateId == target.FateId => target.Position,
            _ => throw new ArgumentOutOfRangeException(nameof(fateId), fateId, "No staging location is registered for this FATE."),
        };

    internal static string GetName(ushort fateId)
    {
        try
        {
            var row = Service.DataManager.GetExcelSheet<Fate>().GetRow(fateId);
            var name = row.Name.ExtractText();
            return string.IsNullOrWhiteSpace(name) ? $"危命任务 {fateId}" : name;
        }
        catch
        {
            return $"危命任务 {fateId}";
        }
    }

    private static string ResolveBNpcName(uint bnpcNameId, string fallback)
    {
        if (bnpcNameId == 0)
            return fallback;

        try
        {
            var sheet = Service.DataManager.GetExcelSheet<BNpcName>();
            if (sheet != null && sheet.TryGetRow(bnpcNameId, out var row))
            {
                var name = row.Singular.ExtractText().Trim();
                if (!string.IsNullOrEmpty(name))
                    return name;
            }
        }
        catch
        {
            // Ignore and use fallback.
        }

        return fallback;
    }
}
