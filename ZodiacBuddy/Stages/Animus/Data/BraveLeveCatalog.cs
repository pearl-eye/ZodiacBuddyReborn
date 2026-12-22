using System;
using System.Collections.Generic;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace ZodiacBuddy.Stages.Animus.Data;

internal readonly record struct LeveIssuerInfo(
    uint IssuerBaseId,
    string IssuerName,
    byte GrandCompanyId,
    string GrandCompanyName,
    string DisplayIssuer);

internal static class BraveLeveCatalog
{
    private const uint BattlecraftMenuRowId = 1;
    private const uint MaelstromMenuRowId = 9;
    private const uint TwinAdderMenuRowId = 10;
    private const uint ImmortalFlamesMenuRowId = 11;
    private const uint CollectRewardMenuRowId = 13;
    private const uint LargeScaleBattlecraftMenuRowId = 14;
    private const uint CompanyLeveAssignmentRowId = 393246;
    private const uint BattlecraftAssignmentTypeRowId = 1;
    private const uint BattlecraftAddonRowId = 594;

    private static readonly string[] GrandCompanyBridgeFallbackKeywords =
    [
        "Grand Company",
        "Company Leve",
        "军队理符",
        "大国防联军",
        "军团理符",
    ];

    private static readonly string[] BattlecraftFallbackKeywords =
    [
        "Battlecraft",
        "佣兵任务",
        "佣兵作业",
        "佣兵",
    ];

    private static readonly string[] ExcludedMenuPrefixes =
    [
        "About ",
        "关于",
        "Large-scale",
        "大规模",
    ];

    internal static LeveIssuerInfo GetIssuerInfo(uint leveId)
    {
        var (fallbackGcId, fallbackBaseId, fallbackIssuerName) = leveId switch
        {
            643 or 644 or 645 or 646 or 647 => ((byte)0, 1002398u, "Rurubana"),
            649 or 650 or 652 => ((byte)0, 1002401u, "Voilinaut"),
            657 or 658 or 659 => ((byte)0, 1004348u, "K'leytai"),
            848 or 849 => ((byte)1, 1007069u, "Lodille"),
            853 or 855 => ((byte)2, 1007069u, "Lodille"),
            859 or 860 => ((byte)3, 1007069u, "Lodille"),
            863 or 865 => ((byte)1, 1007070u, "Eidhart"),
            868 or 870 => ((byte)2, 1007070u, "Eidhart"),
            873 or 875 => ((byte)3, 1007070u, "Eidhart"),
            _ => throw new ArgumentException($"Unregistered leve: {leveId}"),
        };

        var issuerBaseId = fallbackBaseId;
        var gcId = fallbackGcId;

        try
        {
            var leveSheet = Service.DataManager.GetExcelSheet<Leve>();
            if (leveSheet != null && leveSheet.TryGetRow(leveId, out var leveRow))
            {
                var sheetIssuerBaseId = leveRow.LevelLevemete.ValueNullable?.Object.RowId ?? 0u;
                if (sheetIssuerBaseId != 0)
                    issuerBaseId = sheetIssuerBaseId;

                gcId = leveRow.LeveAssignmentType.RowId switch
                {
                    13 => 1,
                    14 => 2,
                    15 => 3,
                    _ => fallbackGcId,
                };
            }
        }
        catch
        {
            // Fall back to static catalog IDs if game sheets are unavailable.
        }

        var issuerName = ResolveENpcName(issuerBaseId, fallbackIssuerName);
        var gcName = gcId == 0 ? string.Empty : GetGrandCompanyName(gcId);
        var displayIssuer = string.IsNullOrEmpty(gcName) ? issuerName : $"{issuerName} ({gcName})";

        return new LeveIssuerInfo(issuerBaseId, issuerName, gcId, gcName, displayIssuer);
    }

    internal static string GetIssuer(uint leveId)
        => GetIssuerInfo(leveId).DisplayIssuer;

    internal static string ResolveIssuerName(LeveObjectiveDefinition target)
    {
        if (!string.IsNullOrWhiteSpace(target.IssuerName))
            return target.IssuerName;

        var issuer = target.Issuer ?? string.Empty;
        var suffix = issuer.IndexOf(" (", StringComparison.Ordinal);
        return suffix < 0 ? issuer : issuer[..suffix];
    }

    internal static byte ResolveGrandCompanyId(LeveObjectiveDefinition target)
    {
        if (target.GrandCompanyId is >= 1 and <= 3)
            return target.GrandCompanyId;

        var issuer = target.Issuer ?? string.Empty;
        if (string.IsNullOrEmpty(issuer))
            return 0;

        for (byte gcId = 1; gcId <= 3; gcId++)
        {
            var localized = GetGrandCompanyName(gcId);
            if (!string.IsNullOrEmpty(localized) && issuer.Contains(localized, StringComparison.OrdinalIgnoreCase))
                return gcId;

            var fallback = GetFallbackGrandCompanyName(gcId);
            if (!string.IsNullOrEmpty(fallback) && issuer.Contains(fallback, StringComparison.OrdinalIgnoreCase))
                return gcId;
        }

        return 0;
    }

    internal static string GetGrandCompanyName(byte gcId)
    {
        var fallback = GetFallbackGrandCompanyName(gcId);
        if (gcId == 0)
            return string.Empty;

        try
        {
            var sheet = Service.DataManager.GetExcelSheet<GrandCompany>();
            if (sheet != null && sheet.TryGetRow(gcId, out var row))
            {
                var name = row.Name.ExtractText().Trim();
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

    internal static string GetGrandCompanyMenuLabel(byte gcId)
    {
        var rowId = gcId switch
        {
            1 => MaelstromMenuRowId,
            2 => TwinAdderMenuRowId,
            3 => ImmortalFlamesMenuRowId,
            _ => 0u,
        };
        return rowId == 0 ? string.Empty : GetGuildleveAssignmentMenuText(rowId);
    }

    internal static bool IsExactGrandCompanyMenuEntry(string entryText, byte gcId)
    {
        var label = GetGrandCompanyMenuLabel(gcId);
        return !string.IsNullOrEmpty(label)
            && entryText.Trim().Equals(label, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsGrandCompanyMenuEntry(string entryText, byte gcId)
    {
        if (gcId == 0 || string.IsNullOrWhiteSpace(entryText) || IsExcludedMenuEntry(entryText))
            return false;

        var trimmed = entryText.Trim();
        var exactLabel = GetGrandCompanyMenuLabel(gcId);
        if (!string.IsNullOrEmpty(exactLabel) && trimmed.Equals(exactLabel, StringComparison.OrdinalIgnoreCase))
            return true;

        var localizedGc = GetGrandCompanyName(gcId);
        if (!string.IsNullOrEmpty(localizedGc) && trimmed.Contains(localizedGc, StringComparison.OrdinalIgnoreCase))
            return true;

        var assignmentName = GetLeveAssignmentTypeName((uint)(12 + gcId));
        if (!string.IsNullOrEmpty(assignmentName) && trimmed.Contains(assignmentName, StringComparison.OrdinalIgnoreCase))
            return true;

        var fallbackGc = GetFallbackGrandCompanyName(gcId);
        return !string.IsNullOrEmpty(fallbackGc) && trimmed.Contains(fallbackGc, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsGrandCompanyBridgeMenuEntry(string entryText)
    {
        if (string.IsNullOrWhiteSpace(entryText) || IsExcludedMenuEntry(entryText))
            return false;

        var trimmed = entryText.Trim();
        var assignmentType = GetGuildleveAssignmentTypeText(CompanyLeveAssignmentRowId);
        if (!string.IsNullOrEmpty(assignmentType) && trimmed.Contains(assignmentType, StringComparison.OrdinalIgnoreCase))
            return true;

        foreach (var keyword in GrandCompanyBridgeFallbackKeywords)
        {
            if (trimmed.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    internal static bool IsExactBattlecraftMenuEntry(string entryText)
    {
        var label = GetGuildleveAssignmentMenuText(BattlecraftMenuRowId);
        return !string.IsNullOrEmpty(label)
            && entryText.Trim().Equals(label, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsBattlecraftMenuEntry(string entryText)
    {
        if (string.IsNullOrWhiteSpace(entryText) || IsExcludedMenuEntry(entryText))
            return false;

        var trimmed = entryText.Trim();
        var largeScaleLabel = GetGuildleveAssignmentMenuText(LargeScaleBattlecraftMenuRowId);
        if (!string.IsNullOrEmpty(largeScaleLabel) && trimmed.Equals(largeScaleLabel, StringComparison.OrdinalIgnoreCase))
            return false;

        foreach (var label in GetBattlecraftMenuCandidates())
        {
            if (!string.IsNullOrEmpty(label) && trimmed.Contains(label, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    internal static bool IsRewardMenuEntry(string entryText)
    {
        if (string.IsNullOrWhiteSpace(entryText))
            return false;

        var trimmed = entryText.Trim();
        var rewardLabel = GetGuildleveAssignmentMenuText(CollectRewardMenuRowId);
        if (!string.IsNullOrEmpty(rewardLabel) && trimmed.Contains(rewardLabel, StringComparison.OrdinalIgnoreCase))
            return true;

        return trimmed.Contains("Collect Reward", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("领取报酬", StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> GetBattlecraftMenuCandidates()
    {
        yield return GetGuildleveAssignmentMenuText(BattlecraftMenuRowId);
        yield return GetLeveAssignmentTypeName(BattlecraftAssignmentTypeRowId);
        yield return GetAddonText(BattlecraftAddonRowId);
        foreach (var fallback in BattlecraftFallbackKeywords)
            yield return fallback;
    }

    private static bool IsExcludedMenuEntry(string entryText)
    {
        var trimmed = entryText.Trim();
        foreach (var prefix in ExcludedMenuPrefixes)
        {
            if (trimmed.Contains(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static string ResolveENpcName(uint enpcId, string fallback)
    {
        if (enpcId == 0)
            return fallback;

        try
        {
            var sheet = Service.DataManager.GetExcelSheet<ENpcResident>();
            if (sheet != null && sheet.TryGetRow(enpcId, out var row))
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

    private static string GetGuildleveAssignmentMenuText(uint rowId)
    {
        try
        {
            var sheet = Service.DataManager.GetExcelSheet<RawRow>(name: "leve/GuildleveAssignment");
            if (sheet != null && sheet.TryGetRow(rowId, out var row))
                return row.ReadStringColumn(1).ExtractText().Trim();
        }
        catch
        {
            // Ignore if sheet cannot be loaded.
        }

        return string.Empty;
    }

    private static string GetGuildleveAssignmentTypeText(uint rowId)
    {
        try
        {
            var sheet = Service.DataManager.GetExcelSheet<GuildleveAssignment>();
            if (sheet != null && sheet.TryGetRow(rowId, out var row))
                return row.Type.ExtractText().Trim();
        }
        catch
        {
            // Ignore if sheet cannot be loaded.
        }

        return string.Empty;
    }

    private static string GetLeveAssignmentTypeName(uint rowId)
    {
        try
        {
            var sheet = Service.DataManager.GetExcelSheet<LeveAssignmentType>();
            if (sheet != null && sheet.TryGetRow(rowId, out var row))
                return row.Name.ExtractText().Trim();
        }
        catch
        {
            // Ignore if sheet cannot be loaded.
        }

        return string.Empty;
    }

    private static string GetAddonText(uint rowId)
    {
        try
        {
            var sheet = Service.DataManager.GetExcelSheet<Addon>();
            if (sheet != null && sheet.TryGetRow(rowId, out var row))
                return row.Text.ExtractText().Trim();
        }
        catch
        {
            // Ignore if sheet cannot be loaded.
        }

        return string.Empty;
    }

    private static string GetFallbackGrandCompanyName(byte gcId)
        => gcId switch
        {
            1 => "Maelstrom",
            2 => "Order of the Twin Adder",
            3 => "Immortal Flames",
            _ => string.Empty,
        };
}
