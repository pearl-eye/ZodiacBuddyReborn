using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.RegularExpressions;

namespace ZodiacBuddy.Stages.Animus.Data;

internal enum BookExchangeCategory
{
    Unknown,
    FireSky,
    WaterSky,
    WindSky,
    EarthSky,
    FireNether,
    WaterNether,
}

internal readonly record struct BookExchangeCandidate(
    int EntryIndex, BookExchangeCategory Category, uint NextBookId, int PriorityRank);

internal static class BookExchangeCatalog
{
    internal const uint MorDhonaTerritoryId = 156;
    internal const uint RevenantsTollAetheryteId = 24;
    internal const uint GjusanaBaseId = 1006976;
    internal const uint GjusanaLevelId = 4697831;
    internal const uint PoeticsItemId = 28;
    internal const int BookPoeticsCost = 100;
    private const uint GetNoteCustomTalkId = 721063;
    private const uint CancelNoteCustomTalkId = 721064;
    private const uint NoteTalkCustomTalkId = 721066;
    private const string GetNoteDialogSheetName = "custom/001/CmnDefRelicWeapon025GetNote_00167";

    private static readonly Vector3 FallbackGjusanaPosition = new(71.96f, 33.07f, -706.27f);
    private static readonly uint[] FallbackAtmaItemIds =
    [
        7824, 7825, 7826, 7827, 7828, 7829, 7830, 7831, 7832, 7833, 9251,
    ];

    private static readonly Regex ProgressRegex = new(@"[\[\(（]\s*(\d+)\s*/\s*(\d+)\s*[\]\)）]", RegexOptions.Compiled);
    private static readonly uint[] BookPriorityOrder = [4, 7, 5, 6, 1, 2, 3, 9, 8];
    private static readonly Dictionary<string, BookExchangeCategory> CategoryPrefixes = new(StringComparer.Ordinal)
    {
        ["火天文书"] = BookExchangeCategory.FireSky,
        ["水天文书"] = BookExchangeCategory.WaterSky,
        ["风天文书"] = BookExchangeCategory.WindSky,
        ["土天文书"] = BookExchangeCategory.EarthSky,
        ["火狱文书"] = BookExchangeCategory.FireNether,
        ["水狱文书"] = BookExchangeCategory.WaterNether,
    };

    private static bool _loaded;
    private static Vector3 _gjusanaPosition = FallbackGjusanaPosition;
    private static string _gjusanaName = "古·茱萨娜";
    private static string _morDhonaName = "摩杜纳";
    private static string _getNoteOptionText = "交换«黄道文书»";
    private static string _cancelNoteOptionText = "放弃«黄道文书»";
    private static string _noteTalkOptionText = "关于«黄道文书»";
    private static string _menuCancelText = "取消";
    private static string _menuPldWeaponText = "选择剑之“黄道文书”";
    private static string _menuPldSubWeaponText = "选择盾之“黄道文书”";
    private static readonly HashSet<uint> AtmaItemIds = [];
    private static readonly List<string> NoAtmaMarkers = [];
    private static readonly List<string> AllBooksCompleteMarkers = [];
    private static readonly List<string> CategoryCompleteMarkers = [];
    private static readonly List<string> HoldingUnfinishedBookMarkers = [];
    private static readonly List<string> MismatchAbandonMarkers = [];
    private static readonly List<string> ExchangeConfirmMarkers = [];
    private static readonly List<string> InsufficientPoeticsMarkers = [];

    internal static Vector3 GjusanaPosition
    {
        get
        {
            EnsureLoaded();
            return _gjusanaPosition;
        }
    }

    internal static string GjusanaName
    {
        get
        {
            EnsureLoaded();
            return _gjusanaName;
        }
    }

    internal static string MorDhonaName
    {
        get
        {
            EnsureLoaded();
            return _morDhonaName;
        }
    }

    internal static unsafe bool HasEquippedAtmaWeapon(out bool hasMainHandAtma, out bool hasOffHandAtma)
    {
        EnsureLoaded();
        hasMainHandAtma = false;
        hasOffHandAtma = false;

        var inventory = InventoryManager.Instance();
        if (inventory == null)
            return false;

        var mainHand = inventory->GetInventorySlot(InventoryType.EquippedItems, 0);
        if (mainHand != null && AtmaItemIds.Contains(mainHand->ItemId))
            hasMainHandAtma = true;

        var offHand = inventory->GetInventorySlot(InventoryType.EquippedItems, 1);
        if (offHand != null && AtmaItemIds.Contains(offHand->ItemId))
            hasOffHandAtma = true;

        return hasMainHandAtma || hasOffHandAtma;
    }

    internal static unsafe int GetPoeticsCount()
    {
        var inventory = InventoryManager.Instance();
        if (inventory == null)
            return -1;

        var count = inventory->GetItemCountInContainer(PoeticsItemId, InventoryType.Currency);
        if (count <= 0)
            count = inventory->GetInventoryItemCount(PoeticsItemId);
        return count;
    }

    internal static bool IsGetNoteMenuEntry(string text)
    {
        EnsureLoaded();
        var normalized = NormalizeText(text);
        if (string.IsNullOrEmpty(normalized))
            return false;

        var expected = NormalizeText(_getNoteOptionText);
        if (!string.IsNullOrEmpty(expected) && normalized.Equals(expected, StringComparison.OrdinalIgnoreCase))
            return true;

        var cancel = NormalizeText(_cancelNoteOptionText);
        var talk = NormalizeText(_noteTalkOptionText);
        if ((!string.IsNullOrEmpty(cancel) && normalized.Equals(cancel, StringComparison.OrdinalIgnoreCase))
            || (!string.IsNullOrEmpty(talk) && normalized.Equals(talk, StringComparison.OrdinalIgnoreCase)))
            return false;

        return !string.IsNullOrEmpty(expected) && normalized.Contains(expected, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsCancelMenuEntry(string text)
    {
        EnsureLoaded();
        var normalized = NormalizeText(text);
        if (string.IsNullOrEmpty(normalized))
            return false;

        var cancel = NormalizeText(_menuCancelText);
        return (!string.IsNullOrEmpty(cancel) && normalized.Equals(cancel, StringComparison.OrdinalIgnoreCase))
            || normalized.Equals("取消", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("Cancel", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("キャンセル", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsPldWeaponMenuEntry(string text)
    {
        EnsureLoaded();
        return MatchesEntry(text, _menuPldWeaponText);
    }

    internal static bool IsPldSubWeaponMenuEntry(string text)
    {
        EnsureLoaded();
        return MatchesEntry(text, _menuPldSubWeaponText);
    }

    internal static int GetBookPriorityRank(uint bookId)
    {
        var rank = Array.IndexOf(BookPriorityOrder, bookId);
        return rank < 0 ? int.MaxValue : rank;
    }

    internal static int GetPaladinShieldMinimumPriorityRank()
        => Math.Min(GetBookPriorityRank(6), GetBookPriorityRank(3));

    internal static BookExchangeCategory IdentifyBookCategory(string entryText)
    {
        EnsureLoaded();
        return CategoryPrefixes.GetValueOrDefault(GetCategoryPrefix(entryText), BookExchangeCategory.Unknown);
    }

    private static string GetCategoryPrefix(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var end = text.IndexOfAny(['(', '（', '[']);
        return NormalizeText(end < 0 ? text : text[..end]);
    }

    internal static bool IsValidBookCategoryTotal(BookExchangeCategory category, int total) => category switch
    {
        BookExchangeCategory.FireSky or BookExchangeCategory.WaterSky => total is 2 or 3,
        BookExchangeCategory.WindSky => total == 2,
        BookExchangeCategory.EarthSky or BookExchangeCategory.FireNether or BookExchangeCategory.WaterNether => total == 1,
        _ => false,
    };

    internal static bool TryResolveNextBook(BookExchangeCategory category, int completed, int total, out uint nextBookId, out int priorityRank)
    {
        nextBookId = 0;
        priorityRank = int.MaxValue;
        if (completed < 0 || completed >= total)
            return false;

        // 骑士剑的火天、水天各只有两卷，狱篇由盾的独立菜单提供。
        ReadOnlySpan<uint> sequence = (category, total) switch
        {
            (BookExchangeCategory.FireSky, 3) => [1, 2, 3],
            (BookExchangeCategory.FireSky, 2) => [1, 2],
            (BookExchangeCategory.WaterSky, 3) => [4, 5, 6],
            (BookExchangeCategory.WaterSky, 2) => [4, 5],
            (BookExchangeCategory.WindSky, 2) => [7, 8],
            (BookExchangeCategory.EarthSky, 1) => [9],
            (BookExchangeCategory.FireNether, 1) => [3],
            (BookExchangeCategory.WaterNether, 1) => [6],
            _ => [],
        };
        if (sequence.IsEmpty)
            return false;

        nextBookId = sequence[completed];
        priorityRank = GetBookPriorityRank(nextBookId);
        return true;
    }

    internal static string GetBookShortName(uint bookId) => bookId switch
    {
        1 => "火天一",
        2 => "火天二",
        3 => "火狱一",
        4 => "水天一",
        5 => "水天二",
        6 => "水狱一",
        7 => "风天一",
        8 => "风天二",
        9 => "土天一",
        _ => $"文书#{bookId}",
    };

    internal static bool TryParseBookProgress(string text, out int completed, out int total)
    {
        completed = 0;
        total = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var match = ProgressRegex.Match(text);
        if (!match.Success)
            return false;

        return int.TryParse(match.Groups[1].Value, out completed)
            && int.TryParse(match.Groups[2].Value, out total)
            && completed >= 0 && total > 0 && completed <= total;
    }

    internal static bool IsAllBooksCompleteText(string text)
    {
        EnsureLoaded();
        return MatchesAnyMarker(text, AllBooksCompleteMarkers)
            || ContainsAnyNormalized(text, "已经没有和那件武器相关", "已将当前武器的黄道文书全部完成");
    }

    internal static bool IsInsufficientPoeticsText(string text)
    {
        EnsureLoaded();
        return MatchesAnyMarker(text, InsufficientPoeticsMarkers)
            || ContainsAnyNormalized(text, "神典石不够", "1卷古书要100个");
    }

    internal static bool IsNoAtmaWeaponText(string text)
    {
        EnsureLoaded();
        return MatchesAnyMarker(text, NoAtmaMarkers)
            || ContainsAnyNormalized(text, "装备上相称的武器", "装备上上古武器·魂晶和古·茱萨娜对话");
    }

    internal static bool IsHoldingUnfinishedBookText(string text)
    {
        EnsureLoaded();
        return MatchesAnyMarker(text, HoldingUnfinishedBookMarkers)
            || ContainsAnyNormalized(text, "你还有没看完的", "需要完成或丢弃当前持有的黄道文书");
    }

    internal static bool IsCategoryCompleteText(string text)
    {
        EnsureLoaded();
        return MatchesAnyMarker(text, CategoryCompleteMarkers)
            || ContainsAnyNormalized(text, "已经把那个种类的古书都看完了");
    }

    internal static bool IsMismatchAbandonYesNoText(string text)
    {
        EnsureLoaded();
        return MatchesAnyMarker(text, MismatchAbandonMarkers)
            || ContainsAnyNormalized(text, "进度不符", "要放弃当前所持的");
    }

    internal static bool IsBookExchangeConfirmYesNoText(string text, uint expectedBookId = 0)
    {
        if (expectedBookId == 0 || Array.IndexOf(BookPriorityOrder, expectedBookId) < 0
            || string.IsNullOrWhiteSpace(text) || IsMismatchAbandonYesNoText(text)
            || ContainsAnyNormalized(text, "放弃", "丢弃", "舍弃", "抛弃", "覆盖", "销毁", "取消当前"))
            return false;

        var normalized = NormalizeText(text);
        if (!normalized.Contains("交换") && !normalized.Contains("兑换"))
            return false;

        foreach (var marker in ExchangeConfirmMarkers)
        {
            if (!normalized.Contains(marker, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        // 无卷名的确认框可以通过，明确提及其他卷时一律拒绝。
        var mentionsExpectedBook = false;
        foreach (var id in BookPriorityOrder)
        {
            var shortName = GetBookShortName(id);
            var mentioned = normalized.Contains($"{shortName[..2]}文书第{shortName[2]}卷");
            if (!mentioned && BraveBook.TryGetValue(id, out var book))
            {
                var name = NormalizeText(book.Name);
                mentioned = name.Length > 0 && normalized.Contains(name, StringComparison.OrdinalIgnoreCase);
            }

            if (!mentioned)
                continue;
            if (id != expectedBookId)
                return false;
            mentionsExpectedBook = true;
        }

        // 仅有一个静态片段时仍需完整的中文确认特征。
        return ExchangeConfirmMarkers.Count >= 2
            || normalized.Contains("亚拉戈诗学神典石")
            || (normalized.Contains("神典石") && (normalized.Contains("100")
                || normalized.Contains("黄道文书") || normalized.Contains("古书") || mentionsExpectedBook));
    }

    private static void EnsureLoaded()
    {
        if (_loaded)
            return;

        _loaded = true;
        try
        {
            var levelSheet = Service.DataManager.GetExcelSheet<Level>();
            if (levelSheet != null && levelSheet.TryGetRow(GjusanaLevelId, out var levelRow) && levelRow.Territory.RowId == MorDhonaTerritoryId)
                _gjusanaPosition = new Vector3(levelRow.X, levelRow.Y, levelRow.Z);

            var npcSheet = Service.DataManager.GetExcelSheet<ENpcResident>();
            if (npcSheet != null && npcSheet.TryGetRow(GjusanaBaseId, out var npcRow))
            {
                var name = npcRow.Singular.ExtractText(false, null).Trim();
                if (!string.IsNullOrEmpty(name))
                    _gjusanaName = name;
            }

            var territorySheet = Service.DataManager.GetExcelSheet<TerritoryType>();
            if (territorySheet != null && territorySheet.TryGetRow(MorDhonaTerritoryId, out var territoryRow))
            {
                var placeName = territoryRow.PlaceName.Value.Name.ExtractText(false, null).Trim();
                if (!string.IsNullOrEmpty(placeName))
                    _morDhonaName = placeName;
            }

            var customTalkSheet = Service.DataManager.GetExcelSheet<CustomTalk>();
            if (customTalkSheet != null)
            {
                if (customTalkSheet.TryGetRow(GetNoteCustomTalkId, out var getNoteRow))
                {
                    var text = getNoteRow.MainOption.ExtractText(false, null).Trim();
                    if (!string.IsNullOrEmpty(text))
                        _getNoteOptionText = text;
                }

                if (customTalkSheet.TryGetRow(CancelNoteCustomTalkId, out var cancelRow))
                {
                    var text = cancelRow.MainOption.ExtractText(false, null).Trim();
                    if (!string.IsNullOrEmpty(text))
                        _cancelNoteOptionText = text;
                }

                if (customTalkSheet.TryGetRow(NoteTalkCustomTalkId, out var talkRow))
                {
                    var text = talkRow.MainOption.ExtractText(false, null).Trim();
                    if (!string.IsNullOrEmpty(text))
                        _noteTalkOptionText = text;
                }
            }

            var relicSheet = Service.DataManager.GetExcelSheet<Relic>();
            if (relicSheet != null)
            {
                foreach (var row in relicSheet)
                {
                    if (row.RowId == 0 || row.ItemAtma.RowId == 0)
                        continue;
                    AtmaItemIds.Add(row.ItemAtma.RowId);
                }
            }

            if (AtmaItemIds.Count == 0)
            {
                foreach (var itemId in FallbackAtmaItemIds)
                    AtmaItemIds.Add(itemId);
            }

            LoadDialogMarkers();
        }
        catch (Exception exception)
        {
            Service.PluginLog.Warning($"[ZodiacBuddy/BOOK-EXCHANGE] Failed to load some Lumina book exchange data: {exception.Message}");
            if (AtmaItemIds.Count == 0)
            {
                foreach (var itemId in FallbackAtmaItemIds)
                    AtmaItemIds.Add(itemId);
            }
        }
    }

    private static void LoadDialogMarkers()
    {
        var sheet = Service.DataManager.GetExcelSheet<RawRow>(name: GetNoteDialogSheetName);
        if (sheet == null)
            return;

        foreach (var row in sheet)
        {
            var key = row.ReadStringColumn(0).ExtractText(false, null);
            var rawValue = row.ReadStringColumn(1);
            if (key.EndsWith("_NOTE_TRADE_YESNO_Q", StringComparison.Ordinal))
            {
                // 保留动态参数的边界，避免把书名或数量两侧的固定文字拼接起来。
                var template = rawValue.ExtractText(false, "\n");
                foreach (var part in Regex.Split(template, @"<[^>]*>|[\r\n，。！？、；：,!?;:|]"))
                {
                    var marker = NormalizeText(part);
                    if (marker.Length >= 4 && Regex.IsMatch(marker, @"[\u4e00-\u9fff]") && !ExchangeConfirmMarkers.Contains(marker))
                        ExchangeConfirmMarkers.Add(marker);
                }
                continue;
            }

            var value = rawValue.ExtractText(false, null).Trim();
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(value))
                continue;

            if (key.EndsWith("_MENU_CANCEL", StringComparison.Ordinal))
                _menuCancelText = value;
            else if (key.EndsWith("_MENU_PLD_WEAPON", StringComparison.Ordinal))
                _menuPldWeaponText = value;
            else if (key.EndsWith("_MENU_PLD_SUB_WEAPON", StringComparison.Ordinal))
                _menuPldSubWeaponText = value;
            else if (key.EndsWith("_GJUSANA_000_030", StringComparison.Ordinal) || key.EndsWith("_SYSTEM_000_035", StringComparison.Ordinal))
                AddMarker(NoAtmaMarkers, value);
            else if (key.EndsWith("_GJUSANA_000_040", StringComparison.Ordinal) || key.EndsWith("_SYSTEM_000_045", StringComparison.Ordinal))
                AddMarker(AllBooksCompleteMarkers, value);
            else if (key.EndsWith("_GJUSANA_000_050", StringComparison.Ordinal))
                AddMarker(CategoryCompleteMarkers, value);
            else if (key.EndsWith("_GJUSANA_000_060", StringComparison.Ordinal) || key.EndsWith("_SYSTEM_000_065", StringComparison.Ordinal))
                AddMarker(HoldingUnfinishedBookMarkers, value);
            else if (key.EndsWith("_NOTE_TRADE_YESNO_Q2", StringComparison.Ordinal))
                AddMarker(MismatchAbandonMarkers, value);
            else if (key.EndsWith("_GJUSANA_000_080", StringComparison.Ordinal))
                AddMarker(InsufficientPoeticsMarkers, value);
            else
                AddCategoryPrefix(key, value);
        }
    }

    private static void AddCategoryPrefix(string key, string value)
    {
        var start = key.LastIndexOf("MENU_", StringComparison.Ordinal);
        if (start < 0 || (start > 0 && key[start - 1] != '_'))
            return;

        var category = key[start..] switch
        {
            "MENU_MAIN" or "MENU_MAIN_PLD" => BookExchangeCategory.FireSky,
            "MENU_SUB" or "MENU_SUB_PLD" => BookExchangeCategory.WaterSky,
            "MENU_SELECTION_A" or "MENU_SELECTION_A_PLD" => BookExchangeCategory.WindSky,
            "MENU_SELECTION_B" or "MENU_SELECTION_B_PLD" => BookExchangeCategory.EarthSky,
            "MENU_MAIN_PLD_SUB" => BookExchangeCategory.FireNether,
            "MENU_SUB_PLD_SUB" => BookExchangeCategory.WaterNether,
            _ => BookExchangeCategory.Unknown,
        };
        if (category == BookExchangeCategory.Unknown)
            return;

        var prefix = GetCategoryPrefix(value);
        if (prefix.Length > 0)
            CategoryPrefixes.TryAdd(prefix, category);
    }

    private static void AddMarker(List<string> target, string rawText)
    {
        foreach (var line in rawText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var normalized = NormalizeText(line);
            if (normalized.Length >= 6 && !target.Contains(normalized))
                target.Add(normalized);
        }
    }

    private static bool MatchesEntry(string text, string expected)
    {
        var normalized = NormalizeText(text);
        var normalizedExpected = NormalizeText(expected);
        return !string.IsNullOrEmpty(normalized)
            && !string.IsNullOrEmpty(normalizedExpected)
            && normalized.Equals(normalizedExpected, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesAnyMarker(string text, List<string> markers)
    {
        var normalized = NormalizeText(text);
        if (string.IsNullOrEmpty(normalized))
            return false;

        foreach (var marker in markers)
        {
            if (normalized.Contains(marker, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static bool ContainsAnyNormalized(string text, params string[] needles)
    {
        var normalized = NormalizeText(text);
        if (string.IsNullOrEmpty(normalized))
            return false;

        foreach (var needle in needles)
        {
            if (normalized.Contains(NormalizeText(needle), StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static string NormalizeText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var chars = new char[text.Length];
        var length = 0;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch) || ch is '«' or '»' or '“' or '”' or '"' or '\'' or '《' or '》' or '「' or '」')
                continue;
            chars[length++] = ch;
        }

        return new string(chars, 0, length);
    }
}
