using Dalamud.Game.ClientState.Fates;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Fate;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ZodiacBuddy.Stages.Animus.Data;
using ZodiacBuddy.Systems.Fates;
using DalamudFateState = Dalamud.Game.ClientState.Fates.FateState;

namespace ZodiacBuddy.Stages.Animus;

internal partial class AnimusManager
{
    private const int ExperimentalFillerBackoffSeconds = 30;
    private const uint TwistOfFateStatusId = 1288;

    private FateGrindingMode _fateGrindingMode;
    private ushort _fateGrindingDesiredFateId;
    private ushort _fateGrindingActiveFillerId;
    private int _fateGrindingAttempts;
    private string _fateGrindingStatus = "空闲";
    private FateExecutionResult _fateGrindingLastResult = FateExecutionResult.None;
    private readonly Dictionary<ushort, DateTime> _fateGrindingBackoffUntil = [];
    private readonly FateObservationTracker _fateObservationTracker = new();

    internal FateGrindingSnapshot GetFateGrindingSnapshot()
        => new(
            _fateGrindingMode,
            _fateGrindingMode != FateGrindingMode.None,
            _fateGrindingDesiredFateId,
            _fateGrindingActiveFillerId,
            _fateGrindingStatus,
            _fateGrindingAttempts,
            _fateGrindingLastResult);

    internal unsafe IReadOnlyList<FateRuntimeDiagnostic> GetLiveFateDiagnostics()
    {
        var player = Player.Object;
        var currentFateId = GetCurrentFateId();
        var liveFates = Svc.Fates.Where(fate => fate.FateId != 0).ToArray();
        var liveIds = liveFates.Select(fate => fate.FateId).ToHashSet();
        var bookTargets = BraveBook.GetAllFateTargets();
        var bookTargetIds = bookTargets.Where(target => target.FateId != 0).Select(target => checked((ushort)target.FateId)).ToHashSet();
        var prerequisiteIds = bookTargets
            .Where(target => target.FateId != 0)
            .Select(target => FateMetadata.GetPrerequisite(checked((ushort)target.FateId)))
            .Where(fateId => fateId != 0)
            .ToHashSet();
        var taggedEnemies = liveIds.ToDictionary(fateId => fateId, _ => 0);
        var taggedFriendlies = liveIds.ToDictionary(fateId => fateId, _ => 0);
        var taggedEventObjects = liveIds.ToDictionary(fateId => fateId, _ => 0);
        var taggedOtherObjects = liveIds.ToDictionary(fateId => fateId, _ => 0);
        var taggedActors = liveIds.ToDictionary(fateId => fateId, _ => new List<string>());
        var ruleRaw = new Dictionary<ushort, byte>();
        var ruleNames = new Dictionary<ushort, string>();
        var fateRuleEx = new Dictionary<ushort, ushort>();
        var motivationNpcIds = new Dictionary<ushort, uint>();
        var motivationNpcSummaries = new Dictionary<ushort, string>();
        var objectiveNpcIds = new Dictionary<ushort, uint>();
        var objectiveNpcSummaries = new Dictionary<ushort, string>();
        var sheetEventItemIds = new Dictionary<ushort, uint>();
        var sheetEventItemCounts = new Dictionary<ushort, int>();
        var eventItemIds = new Dictionary<ushort, uint>();
        var eventItemCounts = new Dictionary<ushort, int>();
        var requiredEventItemIds = new Dictionary<ushort, uint>();
        var requiredEventItemCounts = new Dictionary<ushort, int>();
        var turnInEventItemIds = new Dictionary<ushort, uint>();
        var turnInEventItemCounts = new Dictionary<ushort, int>();
        var objectiveMarkerCounts = new Dictionary<ushort, int>();
        var objectiveMarkerSummaries = new Dictionary<ushort, string>();
        var motivationOwners = new Dictionary<uint, ushort>();
        var objectiveOwners = new Dictionary<uint, ushort>();
        var manager = FateManager.Instance();

        foreach (var fate in liveFates)
        {
            var context = manager == null ? null : manager->GetFateById(fate.FateId);
            var motivationNpcId = context == null ? 0u : context->MotivationNpc;
            var objectiveNpcId = context == null ? 0u : context->ObjectiveNpc;
            var runtimeRule = context == null ? (byte)0 : context->Rule;
            var runtimeFateRuleEx = context == null ? (ushort)0 : context->FateRuleEx;
            var sheetEventItemId = GetSheetFateEventItemId(fate.FateId);
            var eventItemId = context == null ? 0u : context->EventItem;
            var requiredEventItemId = context == null ? 0u : context->ReqEventItem;
            var turnInEventItemId = context == null ? 0u : context->TurnInEventItem;

            ruleRaw[fate.FateId] = runtimeRule;
            ruleNames[fate.FateId] = GetFateRuleName(runtimeRule);
            fateRuleEx[fate.FateId] = runtimeFateRuleEx;
            motivationNpcIds[fate.FateId] = motivationNpcId;
            motivationNpcSummaries[fate.FateId] = DescribeUnloadedFateObject(motivationNpcId);
            objectiveNpcIds[fate.FateId] = objectiveNpcId;
            objectiveNpcSummaries[fate.FateId] = DescribeUnloadedFateObject(objectiveNpcId);
            sheetEventItemIds[fate.FateId] = sheetEventItemId;
            sheetEventItemCounts[fate.FateId] = GetFateEventItemCount(sheetEventItemId);
            eventItemIds[fate.FateId] = eventItemId;
            eventItemCounts[fate.FateId] = GetFateEventItemCount(eventItemId);
            requiredEventItemIds[fate.FateId] = requiredEventItemId;
            requiredEventItemCounts[fate.FateId] = GetFateEventItemCount(requiredEventItemId);
            turnInEventItemIds[fate.FateId] = turnInEventItemId;
            turnInEventItemCounts[fate.FateId] = GetFateEventItemCount(turnInEventItemId);
            var markerCount = 0;
            objectiveMarkerSummaries[fate.FateId] = context == null
                ? "不可用"
                : GetFateObjectiveMarkerSummary(context, out markerCount);
            objectiveMarkerCounts[fate.FateId] = markerCount;

            if (motivationNpcId != 0 && motivationNpcId != 0xE0000000)
                motivationOwners[motivationNpcId] = fate.FateId;
            if (objectiveNpcId != 0 && objectiveNpcId != 0xE0000000)
                objectiveOwners[objectiveNpcId] = fate.FateId;
        }

        foreach (var obj in Svc.Objects)
        {
            if (motivationOwners.TryGetValue(obj.EntityId, out var motivationFateId))
                motivationNpcSummaries[motivationFateId] = DescribeLoadedFateObject(obj);
            if (objectiveOwners.TryGetValue(obj.EntityId, out var objectiveFateId))
                objectiveNpcSummaries[objectiveFateId] = DescribeLoadedFateObject(obj);

            var fateId = FateTargeting.GetFateId(obj);
            if (!liveIds.Contains(fateId))
                continue;

            var name = string.IsNullOrWhiteSpace(obj.Name.TextValue) ? "<未命名>" : obj.Name.TextValue;
            var icon = FateTargeting.GetNameplateIconId(obj);
            if (obj.ObjectKind == ObjectKind.EventObj)
            {
                taggedEventObjects[fateId]++;
                taggedActors[fateId].Add($"交互物件 '{name}' 实体={obj.EntityId} 对象={obj.GameObjectId} 图标={icon} 可选中={obj.IsTargetable} 位置={FormatVector(obj.Position)}");
                continue;
            }

            if (obj is IBattleNpc npc)
            {
                var hostile = FateTargeting.IsAttackableEnemy(npc);
                if (hostile)
                    taggedEnemies[fateId]++;
                else
                    taggedFriendlies[fateId]++;
                taggedActors[fateId].Add($"战斗 NPC '{name}' 实体={obj.EntityId} 对象={obj.GameObjectId} 基础编号={npc.BaseId} 名称编号={npc.NameId} 图标={icon} 可选中={obj.IsTargetable} 敌对={hostile} 位置={FormatVector(obj.Position)}");
                continue;
            }

            taggedOtherObjects[fateId]++;
            taggedActors[fateId].Add($"{obj.ObjectKind} '{name}' 实体={obj.EntityId} 对象={obj.GameObjectId} 图标={icon} 可选中={obj.IsTargetable} 位置={FormatVector(obj.Position)}");
        }

        var result = new List<FateRuntimeDiagnostic>(liveFates.Length);
        foreach (var fate in liveFates)
        {
            var hasKnownSpecialHandling = ruleRaw[fate.FateId] is FateRuleCollect or FateRuleEscort or FateRuleDefend
                || FateMetadata.IsEscort(fate.FateId)
                || FateMetadata.GetPrimaryCombatTargetName(fate.FateId) != null
                || FateMetadata.PrefersEventObjects(fate.FateId)
                || FateMetadata.GetFallbackSpawnerName(fate.FateId) != null;
            var actors = taggedActors[fate.FateId];
            result.Add(new FateRuntimeDiagnostic(
                fate.FateId,
                string.IsNullOrWhiteSpace(fate.Name.TextValue) ? FateMetadata.GetName(fate.FateId) : fate.Name.TextValue,
                fate.Description.TextValue,
                fate.Objective.TextValue,
                fate.State,
                (int)fate.Progress,
                (int)fate.HandInCount,
                fate.StartTimeEpoch,
                fate.Duration,
                fate.TimeRemaining,
                fate.HasBonus,
                fate.Level,
                fate.MaxLevel,
                fate.IconId,
                fate.MapIconId,
                fate.TerritoryType.RowId,
                fate.Position,
                fate.Radius,
                player == null || fate.Position == Vector3.Zero ? float.MaxValue : Vector3.Distance(player.Position, fate.Position),
                currentFateId == fate.FateId,
                bookTargetIds.Contains(fate.FateId),
                prerequisiteIds.Contains(fate.FateId),
                hasKnownSpecialHandling,
                taggedEnemies[fate.FateId],
                taggedFriendlies[fate.FateId],
                taggedEventObjects[fate.FateId],
                taggedOtherObjects[fate.FateId],
                actors.Count == 0 ? "暂无已加载的对象" : string.Join(" | ", actors),
                ruleRaw[fate.FateId],
                ruleNames[fate.FateId],
                fateRuleEx[fate.FateId],
                motivationNpcIds[fate.FateId],
                motivationNpcSummaries[fate.FateId],
                objectiveNpcIds[fate.FateId],
                objectiveNpcSummaries[fate.FateId],
                sheetEventItemIds[fate.FateId],
                sheetEventItemCounts[fate.FateId],
                eventItemIds[fate.FateId],
                eventItemCounts[fate.FateId],
                requiredEventItemIds[fate.FateId],
                requiredEventItemCounts[fate.FateId],
                turnInEventItemIds[fate.FateId],
                turnInEventItemCounts[fate.FateId],
                objectiveMarkerCounts[fate.FateId],
                objectiveMarkerSummaries[fate.FateId]));
        }

        return result
            .OrderByDescending(fate => fate.IsCurrentFate)
            .ThenBy(fate => fate.State == DalamudFateState.Running ? 0 : 1)
            .ThenBy(fate => fate.Distance)
            .ThenBy(fate => fate.FateId)
            .ToArray();
    }

    private static string GetFateRuleName(byte rule)
        => rule switch
        {
            1 => "普通",
            2 => "收集",
            3 => "护送",
            4 => "防守",
            5 => "特殊事件",
            6 => "追击",
            7 => "共同作业",
            8 => "庆典",
            0 => "无",
            _ => $"未知（{rule}）",
        };

    private static string DescribeUnloadedFateObject(uint entityId)
        => entityId == 0 || entityId == 0xE0000000
            ? "无"
            : $"对象 {entityId}（尚未加载）";

    private static string DescribeLoadedFateObject(IGameObject obj)
    {
        var name = string.IsNullOrWhiteSpace(obj.Name.TextValue) ? "<未命名>" : obj.Name.TextValue;
        return $"{obj.ObjectKind} '{name}' 实体={obj.EntityId} 对象={obj.GameObjectId} 图标={FateTargeting.GetNameplateIconId(obj)} 可选中={obj.IsTargetable} 位置={FormatVector(obj.Position)}";
    }

    private static string FormatVector(Vector3 position)
        => $"({position.X:F1},{position.Y:F1},{position.Z:F1})";

    private static uint GetSheetFateEventItemId(ushort fateId)
    {
        try
        {
            return Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Fate>().GetRow(fateId).EventItem.RowId;
        }
        catch
        {
            return 0;
        }
    }

    private static unsafe int GetFateEventItemCount(uint itemId)
    {
        if (itemId == 0)
            return 0;

        var inventory = FFXIVClientStructs.FFXIV.Client.Game.InventoryManager.Instance();
        if (inventory == null)
            return 0;

        var keyItems = inventory->GetInventoryContainer(InventoryType.KeyItems);
        if (keyItems == null)
            return 0;

        var count = 0;
        for (var i = 0; i < keyItems->Size; i++)
        {
            var slot = keyItems->GetInventorySlot(i);
            if (slot != null && slot->ItemId == itemId)
                count += (int)slot->Quantity;
        }
        return count;
    }

    private static unsafe string GetFateObjectiveMarkerSummary(FateContext* context, out int count)
    {
        const int objectiveArrayOffset = 0x3D0;
        const int objectiveSize = 0x20;
        const int objectiveSlots = 32;
        count = 0;
        var entries = new List<string>();
        var baseAddress = (byte*)context + objectiveArrayOffset;

        for (var i = 0; i < objectiveSlots; i++)
        {
            var entry = baseAddress + (i * objectiveSize);
            var iconId = *(uint*)(entry + 0x00);
            var targetMarkerLayoutId = *(uint*)(entry + 0x04);
            var position = *(Vector3*)(entry + 0x10);
            var flags = *(uint*)(entry + 0x1C);
            if (iconId == 0 && targetMarkerLayoutId == 0 && flags == 0 && position == Vector3.Zero)
                continue;

            count++;
            entries.Add($"#{i} 图标={iconId} 标记布局={targetMarkerLayoutId} 位置={FormatVector(position)} 标记=0x{flags:X8}");
        }

        return entries.Count == 0 ? "无" : string.Join(" | ", entries);
    }

    internal bool StartDebugFateWithGrinding(uint fateId)
    {
        if (_bookState.AutomationState == BookAutomationState.Running)
        {
            ZodiacBuddyPlugin.PrintError("请先停止自动执行文书，再测试连刷危命任务。");
            return false;
        }

        if (!_fateAutomation.IsTerminal)
        {
            ZodiacBuddyPlugin.PrintError("请先停止当前危命任务，再测试连刷指定目标。");
            return false;
        }

        var target = BraveBook.GetAllFateTargets().FirstOrDefault(candidate => candidate.FateId == fateId);
        if (target.FateId == 0)
            return false;

        StopFateGrindingInternal(true);
        _fateGrindingMode = FateGrindingMode.WaitForSelectedTarget;
        _fateGrindingDesiredFateId = checked((ushort)target.FateId);
        _fateGrindingActiveFillerId = 0;
        _fateGrindingAttempts = 0;
        _fateGrindingLastResult = FateExecutionResult.None;
        _fateGrindingBackoffUntil.Clear();
        _fateGrindingStatus = $"正在{target.ZoneName}查找“{target.Name}”。若尚未出现，将先刷其他危命任务。";
        Svc.Framework.Update -= TickFateGrinding;
        Svc.Framework.Update += TickFateGrinding;
        StartFateAutomation(CreateTargetFateRequest(target, FateExecutionPurpose.DebugTarget, true), null, 0);
        return true;
    }

    internal bool StartGeneralFateGrinding()
    {
        if (_bookState.AutomationState == BookAutomationState.Running)
        {
            ZodiacBuddyPlugin.PrintError("请先停止自动执行文书，再开始连刷危命任务。");
            return false;
        }

        if (!_fateAutomation.IsTerminal)
        {
            ZodiacBuddyPlugin.PrintError("请先停止当前危命任务，再开始连刷。");
            return false;
        }

        StopFateGrindingInternal(true);
        _fateGrindingMode = FateGrindingMode.General;
        _fateGrindingDesiredFateId = 0;
        _fateGrindingActiveFillerId = 0;
        _fateGrindingAttempts = 0;
        _fateGrindingLastResult = FateExecutionResult.None;
        _fateGrindingBackoffUntil.Clear();
        _fateObservationTracker.Reset();
        _fateGrindingStatus = "已开启当前区域的危命任务连刷。";
        Svc.Framework.Update -= TickFateGrinding;
        Svc.Framework.Update += TickFateGrinding;
        TickFateGrinding(Svc.Framework);
        return true;
    }

    internal bool StartDebugLiveFate(uint fateId)
    {
        if (_bookState.AutomationState == BookAutomationState.Running)
        {
            ZodiacBuddyPlugin.PrintError("请先停止自动执行文书，再测试当前区域的危命任务。");
            return false;
        }

        if (!_fateAutomation.IsTerminal)
        {
            ZodiacBuddyPlugin.PrintError("请先停止当前危命任务，再开始新的测试。");
            return false;
        }

        if (!TryGetFate(checked((ushort)fateId), out var fate))
            return false;

        StopFateGrindingInternal(true);
        StartExperimentalFiller(fate, FateExecutionPurpose.DebugFiller);
        return true;
    }

    internal void StopFateGrinding()
        => StopFateGrindingInternal(true);

    internal void StopGeneralFateGrinding()
    {
        if (_fateGrindingMode == FateGrindingMode.General)
            StopFateGrindingInternal(true);
    }

    private void StopFateGrindingInternal(bool cancelChild)
    {
        Svc.Framework.Update -= TickFateGrinding;
        var wasActive = _fateGrindingMode != FateGrindingMode.None;
        _fateGrindingMode = FateGrindingMode.None;
        _fateGrindingDesiredFateId = 0;
        _fateGrindingActiveFillerId = 0;
        _fateGrindingStatus = "空闲";
        _fateGrindingBackoffUntil.Clear();
        _fateObservationTracker.Reset();

        if (!cancelChild || !wasActive || _fateAutomation.IsTerminal)
            return;

        if (_fateContext.Request.Purpose is FateExecutionPurpose.DebugTarget or FateExecutionPurpose.DebugFiller or FateExecutionPurpose.GeneralGrinder)
            PreemptFateAutomation(_fateContext.Request.Purpose == FateExecutionPurpose.GeneralGrinder
                ? "已手动停止连刷危命任务。"
                : "已手动停止危命任务连刷测试。");
    }

    private void TickFateGrinding(IFramework _)
    {
        if (_fateGrindingMode == FateGrindingMode.None)
            return;

        if (_bookState.AutomationState == BookAutomationState.Running)
        {
            StopFateGrindingInternal(true);
            return;
        }

        if (_fateGrindingMode == FateGrindingMode.WaitForSelectedTarget)
        {
            TickSelectedFateGrinding();
            return;
        }

        TickGeneralFateGrinding();
    }

    private void TickSelectedFateGrinding()
    {
        var desired = BraveBook.GetAllFateTargets().FirstOrDefault(target => target.FateId == _fateGrindingDesiredFateId);
        if (desired.FateId == 0)
        {
            StopFateGrindingInternal(true);
            return;
        }

        if (!_fateAutomation.IsTerminal)
        {
            if (_fateContext.Request.Purpose == FateExecutionPurpose.DebugFiller
                && Service.ClientState.TerritoryType == desired.Position.TerritoryType.RowId
                && IsBookFateActionableInCurrentTerritory(desired))
            {
                var fillerId = _fateContext.Request.FateId;
                if (!RequestFatePreemption($"测试目标“{desired.Name}”（{desired.FateId}）已出现，正在中断“{FateMetadata.GetName(fillerId)}”（{fillerId}）。"))
                {
                    _fateGrindingStatus = _fateContext.FinishFillerBeforeYield
                        ? $"“{desired.Name}”已出现，但无法安全撤离。完成“{FateMetadata.GetName(fillerId)}”（{fillerId}）后再切换。{_fateAutomation.Status}"
                        : $"“{desired.Name}”已出现，正在撤离当前任务。{_fateAutomation.Status}";
                    return;
                }
                _fateGrindingLastResult = _fateAutomation.FinalResult;
                _fateGrindingActiveFillerId = 0;
                _fateGrindingStatus = $"“{desired.Name}”已出现，开始测试。";
                StartFateAutomation(CreateTargetFateRequest(desired, FateExecutionPurpose.DebugTarget, false), null, 0);
            }
            else
            {
                _fateGrindingStatus = _fateContext.Request.Purpose == FateExecutionPurpose.DebugFiller
                    ? $"等待“{desired.Name}”期间，正在执行“{FateMetadata.GetName(_fateContext.Request.FateId)}”（{_fateContext.Request.FateId}）。{_fateAutomation.Status}"
                    : _fateAutomation.Status;
            }
            return;
        }

        if (_fateAutomation.FinalResult.Kind != FateExecutionResultKind.None)
        {
            _fateGrindingLastResult = _fateAutomation.FinalResult;
            if (_fateContext.Request.Purpose == FateExecutionPurpose.DebugFiller
                && _fateGrindingActiveFillerId != 0)
            {
                AddFateGrindingBackoff(_fateGrindingActiveFillerId);
                _fateGrindingActiveFillerId = 0;
            }
            else if (_fateContext.Request.Purpose == FateExecutionPurpose.DebugTarget
                && _fateAutomation.FinalResult.Kind == FateExecutionResultKind.Completed)
            {
                _fateGrindingStatus = $"“{desired.Name}”测试完成。";
                Svc.Framework.Update -= TickFateGrinding;
                _fateGrindingMode = FateGrindingMode.None;
                return;
            }
        }

        if (Service.ClientState.TerritoryType != desired.Position.TerritoryType.RowId)
        {
            _fateGrindingStatus = $"正在返回{desired.ZoneName}，继续等待“{desired.Name}”。";
            StartFateAutomation(CreateTargetFateRequest(desired, FateExecutionPurpose.DebugTarget, true), null, 0);
            return;
        }

        if (IsBookFateActionableInCurrentTerritory(desired))
        {
            _fateGrindingStatus = $"“{desired.Name}”已出现，开始测试。";
            StartFateAutomation(CreateTargetFateRequest(desired, FateExecutionPurpose.DebugTarget, false), null, 0);
            return;
        }

        var excluded = new HashSet<ushort> { checked((ushort)desired.FateId) };
        var prerequisite = FateMetadata.GetPrerequisite(checked((ushort)desired.FateId));
        if (prerequisite != 0)
            excluded.Add(prerequisite);

        if (TrySelectEligibleFillerFate(FateExecutionPurpose.DebugFiller, excluded, _fateGrindingBackoffUntil, out var filler, out _))
        {
            _fateGrindingActiveFillerId = filler.FateId;
            _fateGrindingAttempts++;
            _fateGrindingStatus = $"等待“{desired.Name}”期间，先执行“{FateMetadata.GetName(filler.FateId)}”（{filler.FateId}）。";
            StartExperimentalFiller(filler, FateExecutionPurpose.DebugFiller);
            return;
        }

        _fateGrindingStatus = $"{desired.ZoneName}暂无合适的危命任务，等待“{desired.Name}”或其他任务出现。";
    }

    private void TickGeneralFateGrinding()
    {
        var now = DateTime.Now;
        _fateObservationTracker.Observe(Svc.Fates, Service.ClientState.TerritoryType, now);

        if (!_fateAutomation.IsTerminal)
        {
            _fateGrindingActiveFillerId = _fateContext.Request.FateId;
            _fateGrindingStatus = $"正在连刷“{FateMetadata.GetName(_fateContext.Request.FateId)}”（{_fateContext.Request.FateId}）。{_fateAutomation.Status}";
            return;
        }

        if (_fateAutomation.FinalResult.Kind != FateExecutionResultKind.None
            && _fateContext.Request.Purpose == FateExecutionPurpose.GeneralGrinder
            && _fateGrindingActiveFillerId != 0)
        {
            _fateGrindingLastResult = _fateAutomation.FinalResult;
            AddFateGrindingBackoff(_fateGrindingActiveFillerId);
            _fateGrindingActiveFillerId = 0;
        }

        if (TrySelectGeneralGrinderFate(out var ranked, out var poolSummary))
        {
            var filler = ranked.Candidate.Fate;
            var travelPlan = ranked.TravelPlan;
            _fateGrindingActiveFillerId = filler.FateId;
            _fateGrindingAttempts++;
            _fateGrindingStatus = travelPlan is { } plan && plan.UsesTeleport
                ? $"已选择“{FateMetadata.GetName(filler.FateId)}”（{filler.FateId}，{ranked.Opportunity.Class.DisplayName()}），正在传送至{plan.BestAetheryteName}。"
                : $"已选择“{FateMetadata.GetName(filler.FateId)}”（{filler.FateId}，{ranked.Opportunity.Class.DisplayName()}），正在直接前往。";
            StartExperimentalFiller(filler, FateExecutionPurpose.GeneralGrinder, travelPlan);
            return;
        }

        _fateGrindingStatus = $"当前区域暂无合适的危命任务。{poolSummary.Describe()}";
    }

    private void AddFateGrindingBackoff(ushort fateId)
    {
        if (fateId != 0)
            _fateGrindingBackoffUntil[fateId] = DateTime.Now.AddSeconds(ExperimentalFillerBackoffSeconds);
    }

    private unsafe bool HandleBookFateGrinding(RelicNote* relicNote, BraveBook book)
    {
        if (!_bookState.FateGrindingActive)
            return false;

        if (!_bookCoordinator.IsFateOnlyRemainder(relicNote, book))
        {
            StopBookFateGrinding("文书中出现了危命任务以外的目标", false);
            return false;
        }

        if (_bookCoordinator.TryGetActionableIncompleteFateInCurrentTerritory(relicNote, book, IsBookFateActionableInCurrentTerritory, out var required))
        {
            if (!_fateAutomation.IsTerminal && _fateContext.Request.Purpose == FateExecutionPurpose.Filler)
            {
                if (!RequestFatePreemption($"文书目标“{required.Name}”（{required.FateId}）已出现，正在中断“{_fateContext.Request.Name}”（{_fateContext.Request.FateId}）。"))
                {
                    _bookState.FateGrindingStatus = _fateContext.FinishFillerBeforeYield
                        ? $"文书目标“{required.Name}”已出现，但无法安全撤离。完成当前任务后再切换。{_fateAutomation.Status}"
                        : $"文书目标“{required.Name}”已出现，正在撤离当前任务。{_fateAutomation.Status}";
                    _bookState.AutomationStatus = _bookState.FateGrindingStatus;
                    return true;
                }
            }

            StopBookFateGrinding($"文书目标“{required.Name}”已出现", false);
            _bookCoordinator.RequestFateSweep(relicNote, book, "required FATE became actionable during filler grinding");
            return false;
        }

        if (_bookState.FateTerritoryDwellUntil != DateTime.MinValue && DateTime.Now >= _bookState.FateTerritoryDwellUntil)
        {
            if (!_fateAutomation.IsTerminal && _fateContext.Request.Purpose == FateExecutionPurpose.Filler)
            {
                const string dwellExpiredStatus = "本区域等待时间已到，完成当前任务后将重新检查目标区域。";
                _bookState.FateGrindingStatus = dwellExpiredStatus;
                _bookState.AutomationStatus = dwellExpiredStatus;
                return true;
            }

            StopBookFateGrinding("本区域等待时间已到", false);
            _bookCoordinator.RequestFateSweep(relicNote, book, "FATE territory dwell window elapsed");
            return false;
        }

        if (_bookState.FateGrindingFillerId != 0)
        {
            if (!_fateAutomation.IsTerminal)
            {
                _bookState.FateGrindingStatus = $"正在执行其他危命任务“{FateMetadata.GetName(_bookState.FateGrindingFillerId)}”（{_bookState.FateGrindingFillerId}）。{_fateAutomation.Status}";
                _bookState.AutomationStatus = _bookState.FateGrindingStatus;
                return true;
            }

            _bookState.FateGrindingLastResult = _fateAutomation.FinalResult;
            _bookState.FateGrindingBackoffUntil[_bookState.FateGrindingFillerId] = DateTime.Now.AddSeconds(ExperimentalFillerBackoffSeconds);
            Service.PluginLog.Verbose($"[ZodiacBuddy/BOOK] Filler {_bookState.FateGrindingFillerId} ended with {_fateAutomation.FinalResult.Kind}.");
            _bookState.FateGrindingFillerId = 0;
        }

        var incompleteInCurrentTerritory = book.Fates.Any(target => target.FateSlot is >= 0 and <= 2
            && !relicNote->IsFateComplete(target.FateSlot)
            && target.Position.TerritoryType.RowId == Service.ClientState.TerritoryType);
        if (!incompleteInCurrentTerritory)
        {
            StopBookFateGrinding("当前区域已无未完成的文书危命任务", false);
            return false;
        }

        var excluded = new HashSet<ushort>();
        foreach (var target in book.Fates)
        {
            if (target.FateSlot is < 0 or > 2 || relicNote->IsFateComplete(target.FateSlot) || target.FateId == 0)
                continue;

            var targetId = checked((ushort)target.FateId);
            excluded.Add(targetId);
            var prerequisite = FateMetadata.GetPrerequisite(targetId);
            if (prerequisite != 0)
                excluded.Add(prerequisite);
        }

        if (TrySelectEligibleFillerFate(FateExecutionPurpose.Filler, excluded, _bookState.FateGrindingBackoffUntil, out var filler, out _))
        {
            _bookState.FateGrindingFillerId = filler.FateId;
            _bookState.FateGrindingAttempts++;
            _bookState.FateGrindingStatus = $"等待文书目标期间，先执行“{FateMetadata.GetName(filler.FateId)}”（{filler.FateId}）。";
            _bookState.AutomationStatus = _bookState.FateGrindingStatus;
            StartExperimentalFiller(filler, FateExecutionPurpose.Filler);
            return true;
        }

        var seconds = _bookState.FateTerritoryDwellUntil == DateTime.MinValue
            ? BookFateTerritoryDwellSeconds
            : Math.Max(1, (int)Math.Ceiling((_bookState.FateTerritoryDwellUntil - DateTime.Now).TotalSeconds));
        _bookState.FateGrindingStatus = $"本区域暂无其他合适的危命任务，{seconds} 秒后重新检查各目标区域。";
        _bookState.AutomationStatus = _bookState.FateGrindingStatus;
        return true;
    }

    private unsafe bool TryBeginBookFateGrinding(RelicNote* relicNote, BraveBook book)
    {
        if (!_bookCoordinator.IsFateOnlyRemainder(relicNote, book))
            return false;

        var relevantTerritory = book.Fates.Any(target => target.FateSlot is >= 0 and <= 2
            && !relicNote->IsFateComplete(target.FateSlot)
            && target.Position.TerritoryType.RowId == Service.ClientState.TerritoryType);
        if (!relevantTerritory)
            return false;

        _bookState.FateGrindingActive = true;
        _bookState.FateGrindingFillerId = 0;
        _bookState.FateGrindingStatus = "文书仅剩危命任务，开始尝试连刷本区域的其他任务。";
        _bookState.FateTerritoryDwellUntil = DateTime.Now.AddSeconds(BookFateTerritoryDwellSeconds);
        Service.Plugin.PrintStepProgress("文书仅剩危命任务。等待目标出现期间，将先刷本区域的其他危命任务。");
        return HandleBookFateGrinding(relicNote, book);
    }

    private void StopBookFateGrinding(string reason, bool cancelChild)
    {
        if (!_bookState.FateGrindingActive)
            return;

        if (cancelChild && !_fateAutomation.IsTerminal && _fateContext.Request.Purpose == FateExecutionPurpose.Filler)
            PreemptFateAutomation($"已停止文书危命任务连刷（{reason}）。");

        Service.PluginLog.Verbose($"[ZodiacBuddy/BOOK] FATE grinding stopped: {reason}.");
        _bookState.FateGrindingActive = false;
        _bookState.FateGrindingFillerId = 0;
        _bookState.FateGrindingStatus = string.Empty;
    }

    private FateTravelPlan? CreateGeneralGrinderTravelPlan(IFate fate)
    {
        var player = Player.Object;
        if (player == null || fate.Position == Vector3.Zero)
        {
            Service.PluginLog.Verbose($"[ZodiacBuddy/FATE-TRAVEL] Missing position data for {fate.FateId}; using direct travel.");
            return null;
        }

        var config = Service.Configuration.FateGrinder;
        var allowTeleport = config.UseTeleportsWhenBeneficial && !Service.Configuration.DisableTeleport;
        var plan = FateTravelPlanner.Plan(
            Service.ClientState.TerritoryType,
            player.Position,
            fate.Position,
            allowTeleport);
        return plan;
    }

    private void StartExperimentalFiller(IFate fate, FateExecutionPurpose purpose, FateTravelPlan? travelPlan = null)
    {
        var request = new FateExecutionRequest(
            fate.FateId,
            FateMetadata.GetName(fate.FateId),
            $"区域 {Service.ClientState.TerritoryType}",
            Service.ClientState.TerritoryType,
            null,
            purpose,
            false,
            travelPlan);
        StartFateAutomation(request, null, 0);
    }

    private bool TrySelectEligibleFillerFate(
        FateExecutionPurpose purpose,
        IReadOnlySet<ushort> excluded,
        IReadOnlyDictionary<ushort, DateTime> backoffUntil,
        out IFate selected,
        out FateCandidatePoolSummary poolSummary)
    {
        var candidates = EvaluateFateCandidates(purpose, excluded, backoffUntil, out poolSummary, out _);
        if (FateCandidateRanker.TrySelectLegacy(candidates, out var best))
        {
            selected = best.Fate;
            return true;
        }

        selected = default!;
        return false;
    }

    private bool TrySelectGeneralGrinderFate(
        out FateRankedCandidate selected,
        out FateCandidatePoolSummary poolSummary)
    {
        var candidates = EvaluateFateCandidates(
            FateExecutionPurpose.GeneralGrinder,
            new HashSet<ushort>(),
            _fateGrindingBackoffUntil,
            out poolSummary,
            out _);
        var now = DateTime.Now;
        var inputs = new List<FateGeneralRankInput>();
        foreach (var candidate in candidates)
        {
            if (!candidate.Eligible)
                continue;

            var travelPlan = CreateGeneralGrinderTravelPlan(candidate.Fate);
            var observation = _fateObservationTracker.GetObservation(candidate.FateId, candidate.Progress, now);
            var opportunity = FateOpportunityAnalyzer.Analyze(candidate, travelPlan, observation);
            inputs.Add(new(candidate, travelPlan, observation, opportunity));
        }

        var config = Service.Configuration.FateGrinder;
        var playerHasTwist = PlayerHasTwistOfFate();
        if (!FateCandidateRanker.TrySelectGeneral(
                inputs,
                config.PreferBonusFates,
                playerHasTwist,
                out selected,
                out var runnerUp,
                out var decisiveCriterion,
                out _))
        {
            return false;
        }

        var winnerTravel = selected.TravelSeconds == float.MaxValue ? -1f : selected.TravelSeconds;
        var runnerSummary = runnerUp.Candidate.FateId == 0
            ? "none"
            : $"FateId={runnerUp.Candidate.FateId} '{FateMetadata.GetName(runnerUp.Candidate.FateId)}' via {decisiveCriterion}";
        Service.PluginLog.Verbose($"[ZodiacBuddy/FATE-RANK] Selected {FateMetadata.GetName(selected.Candidate.FateId)} ({selected.Candidate.FateId}), opportunity={selected.Opportunity.Class}, travel={winnerTravel:F1}s, runner-up={runnerSummary}.");
        return true;
    }

    private IReadOnlyList<FateCandidateEvaluation> EvaluateFateCandidates(
        FateExecutionPurpose purpose,
        IReadOnlySet<ushort> excluded,
        IReadOnlyDictionary<ushort, DateTime> backoffUntil,
        out FateCandidatePoolSummary poolSummary,
        out FateCandidateEligibilityPolicy eligibilityPolicy)
    {
        var player = Player.Object;
        var selectionConfig = Service.Configuration.FateGrinder;
        eligibilityPolicy = purpose == FateExecutionPurpose.GeneralGrinder
            ? new FateCandidateEligibilityPolicy(
                selectionConfig.EffectiveMinimumTimeRemainingSeconds,
                selectionConfig.EffectiveMaximumProgressPercent)
            : FateCandidateEligibilityPolicy.Unrestricted;
        var context = new FateCandidateEvaluationContext(
            purpose,
            player?.Position,
            excluded,
            backoffUntil,
            Service.Configuration.FateGrinderBlacklist,
            eligibilityPolicy,
            DateTime.Now);
        var candidates = FateCandidateEvaluator.Evaluate(Svc.Fates, context);
        poolSummary = FateCandidateEvaluator.Summarize(candidates);

        return candidates;
    }

    private static bool PlayerHasTwistOfFate()
    {
        var player = Svc.Objects.LocalPlayer;
        if (player == null)
            return false;
        foreach (var status in player.StatusList)
        {
            if (status.StatusId == TwistOfFateStatusId)
                return true;
        }
        return false;
    }

}
