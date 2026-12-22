using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using ECommons;
using ECommons.Automation;
using ECommons.Automation.UIInput;
using ECommons.DalamudServices;
using ECommons.GameHelpers;
using ECommons.Throttlers;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ZodiacBuddy.Stages.Animus.Data;
using Callback = ECommons.Automation.Callback;
using ZodiacBuddy.Systems.Leves;

namespace ZodiacBuddy.Stages.Animus;

internal partial class AnimusManager
{
    private void DriveActiveLeveProfile()
    {
        if (!LeveExecutionProfiles.TryGet(_leveContext.AutomationTarget.LeveId, out var spec))
        {
            FailLeveAutomation($"尚未配置编号为 {_leveContext.AutomationTarget.LeveId} 的理符任务。");
            return;
        }

        switch (spec.Kind)
        {
            case LeveExecutionKind.BeckonEscort:
                DriveBeckonEscortLeve();
                break;
            case LeveExecutionKind.Rounds:
                DriveLeveRounds(spec);
                break;
            case LeveExecutionKind.DefendCharge:
                DriveDefendChargeLeve(spec);
                break;
            case LeveExecutionKind.TimedCull:
                DriveTimedCullLeve(spec);
                break;
            case LeveExecutionKind.LureAndKill:
                DriveLureAndKillLeve(spec);
                break;
            case LeveExecutionKind.Necrologos:
                DriveNecrologosLeve(spec);
                break;
            default:
                DriveStandardLeveCombat(spec);
                break;
        }
    }
    private unsafe void DriveTimedCullLeve(LeveExecutionSpec spec)
    {
        if (!IsLeveAccepted(_leveContext.AutomationTarget.LeveId, out var work))
        {
            FailLeveAutomation($"执行中的理符任务（编号 {_leveContext.AutomationTarget.LeveId}）已消失。");
            return;
        }

        if (TryBeginLeveReturn(work))
            return;

        if (TryGetTimedCullMinimumState(out var minimumSatisfied, out var snapshot))
        {
            if (!string.Equals(snapshot, _leveContext.TimedCullTodoSnapshot, StringComparison.Ordinal))
            {
                _leveContext.TimedCullTodoSnapshot = snapshot;
                Service.PluginLog.Verbose($"[ZodiacBuddy/LEVE] Timed-cull objective state for LeveId={_leveContext.AutomationTarget.LeveId}: {snapshot}.");
            }

            if (minimumSatisfied)
            {
                ClearLeveCombatTarget("timed-cull minimum objectives satisfied");
                if (_restartNavigation != null || VNavmesh.Path.IsRunning() || VNavmesh.Nav.PathfindInProgress())
                {
                    _automationRun.ReplaceNavigation();
                    ClearLeveNavigationResult();
                }

                _leveContext.AutomationStatus = "已达到限时讨伐的最低要求，等待倒计时结束。";
                if (!_leveContext.TimedCullWaiting)
                {
                    _leveContext.TimedCullWaiting = true;
                    Service.PluginLog.Verbose($"[ZodiacBuddy/LEVE] Minimum timed-cull objectives are satisfied for LeveId={_leveContext.AutomationTarget.LeveId}; stopping proactive kills and waiting for the timer.");
                }
                return;
            }

            if (_leveContext.TimedCullWaiting)
            {
                _leveContext.TimedCullWaiting = false;
                Service.PluginLog.Verbose($"[ZodiacBuddy/LEVE] Timed-cull objective requirements changed for LeveId={_leveContext.AutomationTarget.LeveId}; resuming proactive kills.");
            }
        }
        else if (_leveContext.TimedCullWaiting)
        {
            _leveContext.AutomationStatus = "已达到限时讨伐的最低要求，等待目标状态更新。";
            return;
        }

        DriveStandardLeveCombat(spec);
    }
    private unsafe bool TryGetTimedCullMinimumState(out bool minimumSatisfied, out string snapshot)
    {
        minimumSatisfied = false;
        snapshot = string.Empty;
        var leveDirector = GetActiveLeveDirector();
        if (leveDirector == null)
            return false;

        var objectiveCount = 0;
        var completeCount = 0;
        var states = new List<string>();
        for (var i = 0; i < leveDirector->DirectorTodos.Count; i++)
        {
            ref var todo = ref leveDirector->DirectorTodos[i];
            if (!todo.Enabled)
                continue;

            states.Add($"{todo.Type} current={todo.CurrentCount} needed={todo.NeededCount} complete={todo.Complete}");
            if (todo.Type is not TodoType.FractionBar and not TodoType.Fraction and not TodoType.LargeGrayFraction)
                continue;
            if (todo.NeededCount <= 0)
                continue;

            objectiveCount++;
            var complete = todo.Complete || todo.CurrentCount >= todo.NeededCount;
            if (complete)
                completeCount++;
        }

        minimumSatisfied = objectiveCount > 0 && completeCount == objectiveCount;
        snapshot = objectiveCount > 0
            ? $"minimum={completeCount}/{objectiveCount}; {string.Join(", ", states)}"
            : $"minimum=unknown; {string.Join(", ", states)}";
        return true;
    }
    private unsafe void DriveStandardLeveCombat(LeveExecutionSpec spec)
    {
        if (!IsLeveAccepted(_leveContext.AutomationTarget.LeveId, out var work))
        {
            FailLeveAutomation($"执行中的理符任务（编号 {_leveContext.AutomationTarget.LeveId}）已消失。");
            return;
        }

        if (TryBeginLeveReturn(work))
            return;

        if (TryDriveLeveCombatTarget(GetBestLeveEnemy(spec.PriorityTargetName, spec.PriorityTargetBNpcNameId), "正在讨伐"))
            return;

        if (_leveContext.CombatTargetId != 0)
        {
            _automationRun.ReplaceNavigation();
            ClearLeveNavigationResult();
            _leveContext.CombatTargetId = 0;
            _leveContext.NoObjectiveSince = DateTime.Now;
        }
        if (_leveContext.NoObjectiveSince == DateTime.MinValue)
            _leveContext.NoObjectiveSince = DateTime.Now;
        if ((DateTime.Now - _leveContext.NoObjectiveSince).TotalMilliseconds < LeveObjectiveSettleMs)
        {
            _leveContext.AutomationStatus = "附近没有目标敌人，等待下一波出现。";
            return;
        }
        if (_restartNavigation != null || VNavmesh.Path.IsRunning() || VNavmesh.Nav.PathfindInProgress())
            return;
        if (DateTime.Now < _leveContext.NextMarkerSweepAt)
            return;

        var markers = GetExactLeveMarkers(_leveContext.AutomationTarget).ToArray();
        if (markers.Length == 0)
        {
            _leveContext.AutomationStatus = "未找到目标敌人或同名标记，等待任务更新。";
            return;
        }

        Vector3? nextMarker = null;
        var nextMarkerDistance = float.MaxValue;
        foreach (var marker in markers)
        {
            if (_leveContext.VisitedMarkers.Any(visited => NavigationGeometry.HorizontalDistanceSquared(visited, marker) < LeveVisitedMarkerDistance * LeveVisitedMarkerDistance))
                continue;
            var distance = Player.Object == null ? 0f : Vector3.Distance(Player.Object.Position, marker);
            if (distance >= nextMarkerDistance)
                continue;
            nextMarker = marker;
            nextMarkerDistance = distance;
        }

        if (nextMarker is not Vector3 destination)
        {
            _leveContext.VisitedMarkers.Clear();
            _leveContext.NextMarkerSweepAt = DateTime.Now.AddMilliseconds(LeveMarkerSweepPauseMs);
            _leveContext.AutomationStatus = "已检查所有可见标记。部分标记仍未消失，稍后重新检查。";
            Service.PluginLog.Verbose($"[ZodiacBuddy/LEVE] All {markers.Length} exact-name markers have been visited for LeveId={_leveContext.AutomationTarget.LeveId}; stale markers will not block the next sweep.");
            return;
        }

        if (Player.Object != null
            && (Vector3.Distance(Player.Object.Position, destination) <= LeveMarkerArrivalDistance
                || NavigationGeometry.HorizontalDistanceSquared(Player.Object.Position, destination) <= LeveMarkerHorizontalArrivalDistance * LeveMarkerHorizontalArrivalDistance))
        {
            MarkLeveMarkerVisited(destination);
            _leveContext.NoObjectiveSince = DateTime.Now;
            return;
        }

        _leveContext.FieldNavigationDestination = destination;
        _leveContext.AutomationStatus = $"此处没有目标敌人，正在检查标记（{destination.X:F1}, {destination.Y:F1}, {destination.Z:F1}）。";
        if (!StartSimpleMove(destination, false, HandleLeveMarkerNavigationResult, NavigationPurpose.LeveMapFlagTravel, NavigationRestartPolicy.WalkAfterUnstuck))
            _leveContext.FieldNavigationDestination = null;
    }
    private unsafe void DriveLeveRounds(LeveExecutionSpec spec)
    {
        if (!IsLeveAccepted(_leveContext.AutomationTarget.LeveId, out var work))
        {
            FailLeveAutomation($"执行中的理符任务（编号 {_leveContext.AutomationTarget.LeveId}）已消失。");
            return;
        }

        if (TryBeginLeveReturn(work))
            return;

        if (TryDriveLeveCombatTarget(GetBestLeveEnemy(), "正在清剿伏兵"))
            return;

        ClearLeveCombatTarget("rounds area clear");
        if (FindNearestNamedObject(spec.ObjectiveObjectName, true, spec.ObjectiveObjectBaseIds) is { } destination)
        {
            var distance = Player.Object == null ? 0f : Vector3.Distance(Player.Object.Position, destination.Position);
            _leveContext.AutomationStatus = $"正在前往 {distance:F1} 米外的{spec.ObjectiveObjectName}，触发下一轮伏击。";
            if (distance > LeveRoundsDestinationDistance)
                EnsureLeveProfileNavigation(destination.Position, NavigationPurpose.LeveMapFlagTravel, "巡视地点");
            else
            {
                _automationRun.ReplaceNavigation();
                ClearLeveNavigationResult();
                _leveContext.NoObjectiveSince = DateTime.Now;
            }
            return;
        }

        if (!TryDriveLeveMarkerFallback("未找到巡视地点，正在检查理符任务标记。"))
            _leveContext.AutomationStatus = "未发现伏兵或巡视地点，等待下一轮巡逻。";
    }
    private unsafe void DriveNecrologosLeve(LeveExecutionSpec spec)
    {
        if (!IsLeveAccepted(_leveContext.AutomationTarget.LeveId, out var work))
        {
            FailLeveAutomation($"执行中的理符任务（编号 {_leveContext.AutomationTarget.LeveId}）已消失。");
            return;
        }

        if (TryBeginLeveReturn(work))
            return;

        if (TryDriveLeveCombatTarget(GetBestLeveEnemy(), "正在清剿禁书召唤的敌人"))
            return;

        ClearLeveCombatTarget("Necrologos wave clear");
        if (_leveContext.LastParchmentReadAt != DateTime.MinValue
            && (DateTime.Now - _leveContext.LastParchmentReadAt).TotalMilliseconds < LeveParchmentWaveGraceMs)
        {
            _leveContext.AutomationStatus = "已阅读羊皮纸，原地等待下一波敌人。";
            return;
        }

        if (FindNearestNamedObject(spec.ObjectiveObjectName, true, spec.ObjectiveObjectBaseIds) is { } parchment)
        {
            var distance = Player.Object == null ? 0f : Vector3.Distance(Player.Object.Position, parchment.Position);
            if (distance > LeveObjectiveObjectInteractDistance)
            {
                _leveContext.AutomationStatus = $"正在前往 {distance:F1} 米外的{spec.ObjectiveObjectName}。";
                EnsureLeveProfileNavigation(parchment.Position, NavigationPurpose.LeveMapFlagTravel, "奇怪的羊皮纸");
                return;
            }

            _automationRun.ReplaceNavigation();
            ClearLeveNavigationResult();
            if (Svc.Condition[ConditionFlag.Mounted])
            {
                EnqueueDismount();
                return;
            }

            if (EzThrottler.Throttle("ZBR_LeveParchmentRead", 800))
            {
                TargetSystem.Instance()->Target = (GameObject*)parchment.Address;
                TargetSystem.Instance()->InteractWithObject((GameObject*)parchment.Address, false);
                _leveContext.LastParchmentReadAt = DateTime.Now;
                _leveContext.AutomationStatus = $"已阅读{parchment.Name.TextValue}，等待召唤出的敌人。";
                Service.PluginLog.Verbose($"[ZodiacBuddy/LEVE] Read '{parchment.Name.TextValue}' for Necrologos LeveId={_leveContext.AutomationTarget.LeveId}; waiting for the next wave.");
            }
            return;
        }

        if (!TryDriveLeveMarkerFallback("未发现羊皮纸或敌人，正在检查理符任务标记。"))
            _leveContext.AutomationStatus = "未发现羊皮纸或禁书召唤的敌人，等待目标状态更新。";
    }
    private unsafe void DriveLureAndKillLeve(LeveExecutionSpec spec)
    {
        if (!IsLeveAccepted(_leveContext.AutomationTarget.LeveId, out var work))
        {
            FailLeveAutomation($"执行中的理符任务（编号 {_leveContext.AutomationTarget.LeveId}）已消失。");
            return;
        }

        if (TryBeginLeveReturn(work))
            return;

        var emergedTarget = GetNearestHostileEnemyByName(spec.EmergedTargetName, spec.EmergedTargetBNpcNameId);
        if (emergedTarget != null)
        {
            ResetLeveLureInteractionSettle();
            TryDriveLeveCombatTarget(emergedTarget, "正在讨伐引出的目标");
            return;
        }

        var haveItem = GetLeveKeyItemCount(spec.EventItemId) > 0;
        if (haveItem)
        {
            var spawnedObjective = GetBestLeveEnemy(excludeName: spec.ItemSourceName, excludeBNpcNameId: spec.ItemSourceBNpcNameId);
            if (spawnedObjective != null)
            {
                ResetLeveLureInteractionSettle();
                TryDriveLeveCombatTarget(spawnedObjective, "正在清剿诱饵引来的敌人");
                return;
            }
        }

        if (haveItem && FindNearestNamedObject(spec.PrimeTargetName, true, spec.PrimeTargetBaseIds) is { } prime)
        {
            ClearLeveCombatTarget("using lure item");
            var distance = Player.Object == null ? 0f : Vector3.Distance(Player.Object.Position, prime.Position);
            TargetSystem.Instance()->Target = (GameObject*)prime.Address;
            if (distance > LeveObjectiveObjectInteractDistance)
            {
                ResetLeveLureInteractionSettle();
                _leveContext.AutomationStatus = $"已获得诱饵（编号 {spec.EventItemId}），正在前往 {distance:F1} 米外的{prime.Name.TextValue}。";
                EnsureLeveProfileNavigation(prime.Position, NavigationPurpose.LeveMapFlagTravel, "诱饵设置地点");
                return;
            }

            _automationRun.ReplaceNavigation();
            ClearLeveNavigationResult();
            if (_leveContext.LurePrimeObjectId != prime.GameObjectId)
            {
                _leveContext.LurePrimeObjectId = prime.GameObjectId;
                _leveContext.LurePrimeInRangeAt = DateTime.Now;
            }
            if (_leveContext.LurePrimeInRangeAt == DateTime.MinValue)
                _leveContext.LurePrimeInRangeAt = DateTime.Now;
            if ((DateTime.Now - _leveContext.LurePrimeInRangeAt).TotalMilliseconds < LeveEventItemStationarySettleMs)
            {
                _leveContext.AutomationStatus = $"已抵达{prime.Name.TextValue}，停稳后使用诱饵（编号 {spec.EventItemId}）。";
                return;
            }
            if (_leveContext.LastEventItemUseAt != DateTime.MinValue
                && (DateTime.Now - _leveContext.LastEventItemUseAt).TotalMilliseconds < LeveEventItemUseCooldownMs)
            {
                _leveContext.AutomationStatus = $"已在{prime.Name.TextValue}使用诱饵，等待目标出现。";
                return;
            }

            var actionManager = ActionManager.Instance();
            if (actionManager == null)
                return;
            if (actionManager->GetActionStatus(ActionType.EventItem, spec.EventItemId, prime.GameObjectId) != 0)
            {
                _leveContext.AutomationStatus = $"暂时无法在{prime.Name.TextValue}使用诱饵（编号 {spec.EventItemId}），请稍候。";
                return;
            }

            if (actionManager->UseAction(ActionType.EventItem, spec.EventItemId, prime.GameObjectId))
            {
                _leveContext.LastEventItemUseAt = DateTime.Now;
                _leveContext.AutomationStatus = $"已在{prime.Name.TextValue}使用诱饵（编号 {spec.EventItemId}），等待{spec.EmergedTargetName}出现。";
                Service.PluginLog.Verbose($"[ZodiacBuddy/LEVE] Used lure EventItem={spec.EventItemId} on '{prime.Name.TextValue}' for LeveId={_leveContext.AutomationTarget.LeveId}; waiting for '{spec.EmergedTargetName}'.");
            }
            return;
        }

        ResetLeveLureInteractionSettle();
        if (!haveItem)
        {
            var itemSource = GetNearestHostileEnemyByName(spec.ItemSourceName, spec.ItemSourceBNpcNameId);
            if (itemSource != null)
            {
                TryDriveLeveCombatTarget(itemSource, "正在击杀以下敌人获取诱饵");
                return;
            }
        }

        if (TryDriveLeveCombatTarget(GetBestLeveEnemy(excludeName: haveItem ? spec.ItemSourceName : null, excludeBNpcNameId: haveItem ? spec.ItemSourceBNpcNameId : 0u), "正在清剿诱饵任务目标"))
            return;

        ClearLeveCombatTarget("lure area clear");
        if (!TryDriveLeveMarkerFallback(haveItem
                ? $"已获得诱饵（编号 {spec.EventItemId}），正在寻找设置地点。"
                : $"未发现{spec.ItemSourceName}，正在检查理符任务标记。"))
            _leveContext.AutomationStatus = haveItem
                ? $"已获得诱饵（编号 {spec.EventItemId}），等待设置地点出现。"
                : $"等待{spec.ItemSourceName}或其他任务目标出现。";
    }
    private void ResetLeveLureInteractionSettle()
    {
        _leveContext.LurePrimeObjectId = 0;
        _leveContext.LurePrimeInRangeAt = DateTime.MinValue;
    }
    private unsafe void DriveDefendChargeLeve(LeveExecutionSpec spec)
    {
        if (!IsLeveAccepted(_leveContext.AutomationTarget.LeveId, out var work))
        {
            FailLeveAutomation($"执行中的理符任务（编号 {_leveContext.AutomationTarget.LeveId}）已消失。");
            return;
        }

        if (TryBeginLeveReturn(work))
            return;

        var charge = FindNearestNamedObject(spec.ProtectedChargeName, false, bnpcNameId: spec.ProtectedChargeBNpcNameId);
        if (TryDriveLeveCombatTarget(GetBestLeveDefenseThreat(charge), "正在拦截来袭的"))
            return;

        ClearLeveCombatTarget("defense wave clear");
        var holdPosition = charge?.Position ?? spec.ProtectedHoldPosition;
        if (holdPosition is Vector3 position)
        {
            var distance = Player.Object == null ? 0f : Vector3.Distance(Player.Object.Position, position);
            _leveContext.AutomationStatus = charge != null
                ? $"正在保护{charge.Name.TextValue}，等待下一波敌人。"
                : "已抵达预设防守点，等待下一波敌人。";
            if (distance > LeveEnemyApproachDistance)
                EnsureLeveProfileNavigation(position, NavigationPurpose.LeveMapFlagTravel, "保护目标");
            else if (_restartNavigation != null || VNavmesh.Path.IsRunning() || VNavmesh.Nav.PathfindInProgress())
            {
                _automationRun.ReplaceNavigation();
                ClearLeveNavigationResult();
            }
            return;
        }

        if (!TryDriveLeveMarkerFallback("保护目标尚未出现，在理符标记附近待命。"))
            _leveContext.AutomationStatus = "保护目标尚未出现，等待防卫目标更新。";
    }
    private unsafe bool TryDriveLeveCombatTarget(IBattleNpc? enemy, string statusVerb)
    {
        if (enemy == null)
            return false;

        _leveContext.NoObjectiveSince = DateTime.MinValue;
        _leveContext.NextMarkerSweepAt = DateTime.MinValue;
        if (_leveContext.CombatTargetId != enemy.GameObjectId)
        {
            _automationRun.ReplaceNavigation();
            ClearLeveNavigationResult();
            _leveContext.CombatTargetId = enemy.GameObjectId;
            Service.PluginLog.Verbose($"[ZodiacBuddy/LEVE] Combat target '{enemy.Name.TextValue}' id={enemy.GameObjectId} baseId={enemy.BaseId} selected for LeveId={_leveContext.AutomationTarget.LeveId} profile={GetLeveExecutionProfileName(_leveContext.AutomationTarget.LeveId)}.");
        }

        TargetSystem.Instance()->Target = (GameObject*)enemy.Address;
        StartLeveRotationSolver();
        var distance = Player.Object == null ? 0f : Vector3.Distance(Player.Object.Position, enemy.Position);
        _leveContext.AutomationStatus = $"{statusVerb} {enemy.Name.TextValue}（距离 {distance:F1} 米）。";
        if (distance > LeveEnemyApproachDistance && _restartNavigation == null && !VNavmesh.Path.IsRunning() && !VNavmesh.Nav.PathfindInProgress())
        {
            _leveContext.FieldNavigationDestination = enemy.Position;
            StartSimpleMove(enemy.Position, false, HandleLeveObjectiveNavigationResult, NavigationPurpose.TargetFollow, NavigationRestartPolicy.WalkAfterUnstuck);
        }
        else if (distance <= LeveEnemyApproachDistance && _restartNavigation != null)
        {
            _automationRun.ReplaceNavigation();
            ClearLeveNavigationResult();
        }
        return true;
    }
    private void ClearLeveCombatTarget(string reason)
    {
        if (_leveContext.CombatTargetId != 0)
        {
            _automationRun.ReplaceNavigation();
            ClearLeveNavigationResult();
            _leveContext.CombatTargetId = 0;
        }
        StopLeveRotationSolver(reason);
    }
    private bool TryDriveLeveMarkerFallback(string status)
    {
        if (_restartNavigation != null || VNavmesh.Path.IsRunning() || VNavmesh.Nav.PathfindInProgress())
            return true;
        if (DateTime.Now < _leveContext.NextMarkerSweepAt)
            return true;

        var markers = GetExactLeveMarkers(_leveContext.AutomationTarget).ToArray();
        if (markers.Length == 0)
            return false;

        Vector3? nextMarker = null;
        var nextMarkerDistance = float.MaxValue;
        foreach (var marker in markers)
        {
            if (_leveContext.VisitedMarkers.Any(visited => NavigationGeometry.HorizontalDistanceSquared(visited, marker) < LeveVisitedMarkerDistance * LeveVisitedMarkerDistance))
                continue;
            var distance = Player.Object == null ? 0f : Vector3.Distance(Player.Object.Position, marker);
            if (distance >= nextMarkerDistance)
                continue;
            nextMarker = marker;
            nextMarkerDistance = distance;
        }

        if (nextMarker is not Vector3 destination)
        {
            _leveContext.VisitedMarkers.Clear();
            _leveContext.NextMarkerSweepAt = DateTime.Now.AddMilliseconds(LeveMarkerSweepPauseMs);
            _leveContext.AutomationStatus = status;
            return true;
        }

        if (Player.Object != null
            && (Vector3.Distance(Player.Object.Position, destination) <= LeveMarkerArrivalDistance
                || NavigationGeometry.HorizontalDistanceSquared(Player.Object.Position, destination) <= LeveMarkerHorizontalArrivalDistance * LeveMarkerHorizontalArrivalDistance))
        {
            MarkLeveMarkerVisited(destination);
            return true;
        }

        _leveContext.FieldNavigationDestination = destination;
        _leveContext.AutomationStatus = status;
        if (!StartSimpleMove(destination, false, HandleLeveMarkerNavigationResult, NavigationPurpose.LeveMapFlagTravel, NavigationRestartPolicy.WalkAfterUnstuck))
            _leveContext.FieldNavigationDestination = null;
        return true;
    }
    private static string GetLeveExecutionProfileName(uint leveId)
        => LeveExecutionProfiles.GetName(leveId);
}
