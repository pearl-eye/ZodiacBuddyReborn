using System.Collections.Generic;
using System.Numerics;
using Lumina.Excel.Sheets;

namespace ZodiacBuddy.Systems.Leves;

internal enum LeveExecutionKind
{
    StandardCombat,
    Rounds,
    BeckonEscort,
    DefendCharge,
    TimedCull,
    ImpostorCull,
    LureAndKill,
    Necrologos,
}

internal readonly record struct LeveExecutionSpec(
    uint LeveId,
    LeveExecutionKind Kind,
    uint PriorityTargetBNpcNameId = 0,
    string? PriorityTargetFallbackName = null,
    uint[]? ObjectiveObjectBaseIds = null,
    string? ObjectiveObjectFallbackName = null,
    uint ProtectedChargeBNpcNameId = 0,
    string? ProtectedChargeFallbackName = null,
    Vector3? ProtectedHoldPosition = null,
    uint EventItemId = 0,
    uint ItemSourceBNpcNameId = 0,
    string? ItemSourceFallbackName = null,
    uint[]? PrimeTargetBaseIds = null,
    string? PrimeTargetFallbackName = null,
    uint EmergedTargetBNpcNameId = 0,
    string? EmergedTargetFallbackName = null)
{
    internal string? PriorityTargetName
        => LeveExecutionProfiles.ResolveBNpcName(PriorityTargetBNpcNameId, PriorityTargetFallbackName);

    internal string? ObjectiveObjectName
        => LeveExecutionProfiles.ResolveEObjName(ObjectiveObjectBaseIds, ObjectiveObjectFallbackName);

    internal string? ProtectedChargeName
        => LeveExecutionProfiles.ResolveBNpcName(ProtectedChargeBNpcNameId, ProtectedChargeFallbackName);

    internal string? ItemSourceName
        => LeveExecutionProfiles.ResolveBNpcName(ItemSourceBNpcNameId, ItemSourceFallbackName);

    internal string? PrimeTargetName
        => LeveExecutionProfiles.ResolveEObjName(PrimeTargetBaseIds, PrimeTargetFallbackName);

    internal string? EmergedTargetName
        => LeveExecutionProfiles.ResolveBNpcName(EmergedTargetBNpcNameId, EmergedTargetFallbackName);
}

internal static class LeveExecutionProfiles
{
    internal const uint BeckonEscortBNpcNameId = 1014;

    private static readonly uint[] ParchmentBaseIds = [2001098u, 2001100u, 2001101u];
    private static readonly uint[] DestinationBaseIds = [2001104u];
    private static readonly uint[] PrimeLocationBaseIds = [2000610u];

    private static readonly IReadOnlyDictionary<uint, LeveExecutionSpec> Specs = new Dictionary<uint, LeveExecutionSpec>
    {
        [643] = new(643, LeveExecutionKind.StandardCombat),
        [644] = new(644, LeveExecutionKind.Necrologos, ObjectiveObjectBaseIds: ParchmentBaseIds, ObjectiveObjectFallbackName: "Parchment"),
        [645] = new(645, LeveExecutionKind.LureAndKill, EventItemId: 2000872, ItemSourceBNpcNameId: 1738, ItemSourceFallbackName: "balor's bell", PrimeTargetBaseIds: PrimeLocationBaseIds, PrimeTargetFallbackName: "prime location", EmergedTargetBNpcNameId: 1739, EmergedTargetFallbackName: "balor"),
        [646] = new(646, LeveExecutionKind.Rounds, ObjectiveObjectBaseIds: DestinationBaseIds, ObjectiveObjectFallbackName: "Destination"),
        [647] = new(647, LeveExecutionKind.BeckonEscort),
        [649] = new(649, LeveExecutionKind.Necrologos, ObjectiveObjectBaseIds: ParchmentBaseIds, ObjectiveObjectFallbackName: "Parchment"),
        [650] = new(650, LeveExecutionKind.LureAndKill, EventItemId: 2000880, ItemSourceBNpcNameId: 1762, ItemSourceFallbackName: "downcast hippocerf", PrimeTargetBaseIds: PrimeLocationBaseIds, PrimeTargetFallbackName: "prime location", EmergedTargetBNpcNameId: 1760, EmergedTargetFallbackName: "stegotaur"),
        [652] = new(652, LeveExecutionKind.Rounds, ObjectiveObjectBaseIds: DestinationBaseIds, ObjectiveObjectFallbackName: "Destination"),
        [657] = new(657, LeveExecutionKind.Necrologos, ObjectiveObjectBaseIds: ParchmentBaseIds, ObjectiveObjectFallbackName: "Parchment"),
        [658] = new(658, LeveExecutionKind.LureAndKill, EventItemId: 2000880, ItemSourceBNpcNameId: 1774, ItemSourceFallbackName: "ragged hippogryph", PrimeTargetBaseIds: PrimeLocationBaseIds, PrimeTargetFallbackName: "prime location", EmergedTargetBNpcNameId: 1770, EmergedTargetFallbackName: "Foul River hapalit"),
        [659] = new(659, LeveExecutionKind.Rounds, ObjectiveObjectBaseIds: DestinationBaseIds, ObjectiveObjectFallbackName: "Destination"),
        [848] = new(848, LeveExecutionKind.StandardCombat, PriorityTargetBNpcNameId: 1786, PriorityTargetFallbackName: "Mimas"),
        [849] = new(849, LeveExecutionKind.ImpostorCull),
        [853] = new(853, LeveExecutionKind.TimedCull),
        [855] = new(855, LeveExecutionKind.DefendCharge, ProtectedChargeBNpcNameId: 2242, ProtectedChargeFallbackName: "soldiers' effects"),
        [859] = new(859, LeveExecutionKind.ImpostorCull),
        [860] = new(860, LeveExecutionKind.StandardCombat, PriorityTargetBNpcNameId: 2233, PriorityTargetFallbackName: "frost aevis"),
        [863] = new(863, LeveExecutionKind.TimedCull),
        [865] = new(865, LeveExecutionKind.DefendCharge, ProtectedChargeBNpcNameId: 2243, ProtectedChargeFallbackName: "airship wreckage"),
        [868] = new(868, LeveExecutionKind.DefendCharge, ProtectedChargeBNpcNameId: 1795, ProtectedChargeFallbackName: "research document"),
        [870] = new(870, LeveExecutionKind.TimedCull),
        [873] = new(873, LeveExecutionKind.StandardCombat, PriorityTargetBNpcNameId: 1792, PriorityTargetFallbackName: "Okeanos the Red"),
        [875] = new(875, LeveExecutionKind.DefendCharge, ProtectedHoldPosition: new Vector3(86.878f, -4.935f, -468.179f)),
    };

    internal static bool TryGet(uint leveId, out LeveExecutionSpec spec)
        => Specs.TryGetValue(leveId, out spec);

    internal static LeveExecutionSpec Get(uint leveId)
        => Specs[leveId];

    internal static string GetBeckonEscortName()
        => ResolveBNpcName(BeckonEscortBNpcNameId, "Mine Hound") ?? "Mine Hound";

    internal static string? ResolveBNpcName(uint bnpcNameId, string? fallback)
    {
        if (bnpcNameId == 0)
            return fallback;

        try
        {
            var sheet = Service.DataManager.GetExcelSheet<BNpcName>();
            if (sheet != null && sheet.TryGetRow(bnpcNameId, out var row))
            {
                var text = row.Singular.ExtractText().Trim();
                if (!string.IsNullOrEmpty(text))
                    return text;
            }
        }
        catch
        {
            // Ignore and use fallback.
        }

        return fallback;
    }

    internal static string? ResolveEObjName(uint[]? baseIds, string? fallback)
    {
        if (baseIds == null || baseIds.Length == 0)
            return fallback;

        try
        {
            var sheet = Service.DataManager.GetExcelSheet<EObjName>();
            if (sheet != null)
            {
                foreach (var baseId in baseIds)
                {
                    if (baseId != 0 && sheet.TryGetRow(baseId, out var row))
                    {
                        var text = row.Singular.ExtractText().Trim();
                        if (!string.IsNullOrEmpty(text))
                            return text;
                    }
                }
            }
        }
        catch
        {
            // Ignore and use fallback.
        }

        return fallback;
    }

    internal static string GetName(uint leveId)
        => TryGet(leveId, out var spec)
            ? spec.Kind switch
            {
                LeveExecutionKind.StandardCombat => "standard-combat",
                LeveExecutionKind.Rounds => "rounds-combat",
                LeveExecutionKind.BeckonEscort => "beckon-escort",
                LeveExecutionKind.DefendCharge => "defend-charge",
                LeveExecutionKind.TimedCull => "timed-cull",
                LeveExecutionKind.ImpostorCull => "impostor-cull",
                LeveExecutionKind.LureAndKill => "lure-and-kill",
                LeveExecutionKind.Necrologos => "necrologos",
                _ => "unknown",
            }
            : "unsupported";
}
