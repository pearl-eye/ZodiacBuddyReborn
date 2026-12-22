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
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ZodiacBuddy.Stages.Animus.Data;
using Callback = ECommons.Automation.Callback;
using ZodiacBuddy.Systems.Fates;

namespace ZodiacBuddy.Stages.Animus;

internal partial class AnimusManager
{
    private unsafe void DriveBeckonEscortLeve()
    {
        if (!IsLeveAccepted(_leveContext.AutomationTarget.LeveId, out var work))
        {
            FailLeveAutomation($"执行中的理符任务（编号 {_leveContext.AutomationTarget.LeveId}）已消失。");
            return;
        }

        if (TryBeginLeveReturn(work))
            return;

        var escort = GetLeveEscortActor();
        if (escort == null)
        {
            StopLeveRotationSolver("waiting for the escort objective actor");
            _leveContext.AutomationStatus = "等待带有 71244 标记的护送对象出现。";
            return;
        }

        if (_leveContext.EscortActorId != escort.GameObjectId)
        {
            _leveContext.EscortActorId = escort.GameObjectId;
            ResetLeveEscortMotionTracking();
            Service.PluginLog.Verbose($"[ZodiacBuddy/LEVE] Escort acquired: '{escort.Name.TextValue}' ({escort.GameObjectId}).");
        }

        UpdateLeveEscortMotion(escort);

        var threat = GetBestLeveEscortThreat(escort);
        if (threat != null)
        {
            if (_leveContext.CombatTargetId != threat.GameObjectId)
            {
                _automationRun.ReplaceNavigation();
                ClearLeveNavigationResult();
                _leveContext.EscortLeadNavigationActive = false;
                _leveContext.CombatTargetId = threat.GameObjectId;
                Service.PluginLog.Verbose($"[ZodiacBuddy/LEVE] Escort threat selected: '{threat.Name.TextValue}' ({threat.GameObjectId}).");
            }

            TargetSystem.Instance()->Target = (GameObject*)threat.Address;
            StartLeveRotationSolver();
            var distance = Player.Object == null ? 0f : Vector3.Distance(Player.Object.Position, threat.Position);
            _leveContext.AutomationStatus = $"正在保护{escort.Name.TextValue}，拦截 {distance:F1} 米外的{threat.Name.TextValue}。";
            if (distance > LeveEnemyApproachDistance && _restartNavigation == null && !VNavmesh.Path.IsRunning() && !VNavmesh.Nav.PathfindInProgress())
            {
                _leveContext.FieldNavigationDestination = threat.Position;
                StartSimpleMove(threat.Position, false, HandleLeveObjectiveNavigationResult, NavigationPurpose.TargetFollow, NavigationRestartPolicy.WalkAfterUnstuck);
            }
            return;
        }

        if (_leveContext.CombatTargetId != 0)
        {
            _automationRun.ReplaceNavigation();
            ClearLeveNavigationResult();
            _leveContext.EscortLeadNavigationActive = false;
            _leveContext.CombatTargetId = 0;
        }
        StopLeveRotationSolver("escort area clear");

        var player = Player.Object;
        if (player == null)
            return;

        var distanceToEscort = Vector3.Distance(player.Position, escort.Position);
        if (_leveContext.EscortLeadNavigationActive)
        {
            if (distanceToEscort >= LeveEscortLeadDistance)
            {
                _automationRun.ReplaceNavigation();
                ClearLeveNavigationResult();
                _leveContext.EscortLeadNavigationActive = false;
                _leveContext.AutomationStatus = $"已领先{escort.Name.TextValue} {distanceToEscort:F1} 米，停下招手示意。";
            }
            return;
        }

        if (_restartNavigation != null || VNavmesh.Path.IsRunning() || VNavmesh.Nav.PathfindInProgress())
            return;

        if (distanceToEscort > LeveEscortBeckonDistance)
        {
            _leveContext.AutomationStatus = $"距离护送对象 {distanceToEscort:F1} 米，正在返回招手范围内。";
            EnsureLeveFieldNavigation(escort.Position, NavigationPurpose.TargetFollow, "护送对象");
            return;
        }

        var goal = ResolveLeveEscortGoal(escort);
        if (goal is not Vector3 destination)
        {
            _leveContext.AutomationStatus = $"已到达{escort.Name.TextValue}附近，等待护送终点标记出现。";
            TryBeckonLeveEscort(escort);
            return;
        }

        var escortToGoal = Vector3.Distance(escort.Position, destination);
        var playerToGoal = Vector3.Distance(player.Position, destination);
        var escortNearFinish = escortToGoal <= LeveEscortFinishApproachDistance
            || playerToGoal <= LeveMarkerArrivalDistance && distanceToEscort <= LeveEscortFinishApproachDistance;
        if (escortNearFinish)
        {
            _automationRun.ReplaceNavigation();
            ClearLeveNavigationResult();
            _leveContext.EscortLeadNavigationActive = false;
            if (_leveContext.EscortFinishReachedAt == DateTime.MinValue)
                _leveContext.EscortFinishReachedAt = DateTime.Now;

            var finishSettleMs = (DateTime.Now - _leveContext.EscortFinishReachedAt).TotalMilliseconds;
            if (finishSettleMs < LeveEscortFinishSettleMs)
            {
                _leveContext.AutomationStatus = $"{escort.Name.TextValue}已到达终点，等待游戏确认完成。";
                return;
            }

            _leveContext.AutomationStatus = $"{LeveEscortFinishSettleMs / 1000} 秒后仍未确认护送完成，再次尝试招手。";
            if (TryBeckonLeveEscort(escort))
                _leveContext.EscortFinishReachedAt = DateTime.Now;
            return;
        }

        _leveContext.EscortFinishReachedAt = DateTime.MinValue;
        if (playerToGoal <= LeveMarkerArrivalDistance)
        {
            _leveContext.AutomationStatus = $"已到达终点，正在招手引导{escort.Name.TextValue}通过终点。";
            TryBeckonLeveEscort(escort);
            return;
        }

        if (IsLeveEscortMoving(escort))
        {
            _leveContext.AutomationStatus = $"等待{escort.Name.TextValue}停止移动后继续引导。";
            return;
        }

        if (distanceToEscort >= LeveEscortLeadDistance)
        {
            _leveContext.AutomationStatus = $"在{escort.Name.TextValue}前方约 {distanceToEscort:F1} 米处招手示意。";
            TryBeckonLeveEscort(escort);
            return;
        }

        if (_leveContext.LastBeckonAt != DateTime.MinValue && distanceToEscort > LeveEscortCatchupDistance)
        {
            _leveContext.AutomationStatus = $"{escort.Name.TextValue}停在 {distanceToEscort:F1} 米外，招手示意其靠近后继续。";
            TryBeckonLeveEscort(escort);
            return;
        }

        _leveContext.FieldNavigationDestination = destination;
        _leveContext.EscortLeadNavigationActive = true;
        _leveContext.AutomationStatus = $"沿地面路线前往终点，直到领先{escort.Name.TextValue}约 {LeveEscortLeadDistance:F0} 米。";
        if (!StartSimpleMove(destination, false, HandleLeveEscortLeadNavigationResult, NavigationPurpose.LeveMapFlagTravel, NavigationRestartPolicy.WalkAfterUnstuck))
        {
            _leveContext.EscortLeadNavigationActive = false;
            _leveContext.FieldNavigationDestination = null;
        }
    }
    private void HandleLeveEscortLeadNavigationResult(AnimusNavigationResult result)
    {
        _leveContext.EscortLeadNavigationActive = false;
        ClearLeveNavigationResult();
        if (result == AnimusNavigationResult.Arrived)
        {
            _leveContext.AutomationStatus = "已到达路线终点，等待招手引导护送对象通过终点。";
            return;
        }
        if (result != AnimusNavigationResult.Cancelled)
            _leveContext.AutomationStatus = $"引导路线导航结束（{result.DisplayName()}），正在根据护送对象的位置重新规划。";
    }
    private unsafe IBattleNpc? GetLeveEscortActor()
    {
        var leveDirector = GetActiveLeveDirector();
        if (leveDirector == null)
            return null;

        var player = Player.Object;
        IBattleNpc? fallback = null;
        var fallbackDistance = float.MaxValue;
        foreach (var obj in Svc.Objects)
        {
            if (obj is not IBattleNpc npc
                || npc.IsDead
                || npc.CurrentHp == 0
                || !npc.IsTargetable
                || FateTargeting.GetNameplateIconId(npc) != LeveEnemyNameplateIconId
                || FateTargeting.IsHostileEnemy(npc)
                || !BelongsToLeveDirector(npc, leveDirector))
                continue;

            if (_leveContext.AutomationTarget.LeveId == BeckonEscortLeveTestId && npc.BaseId == BeckonEscortLeveNpcBaseId)
                return npc;

            var distance = player == null ? 0f : Vector3.Distance(player.Position, npc.Position);
            if (distance >= fallbackDistance)
                continue;
            fallback = npc;
            fallbackDistance = distance;
        }
        return fallback;
    }
    private static IBattleNpc? GetBestLeveEscortThreat(IBattleNpc escort)
    {
        var player = Player.Object;
        if (player == null)
            return null;

        var playerId = player.GameObjectId;
        var escortId = escort.GameObjectId;
        var leashSquared = LeveEscortThreatLeashDistance * LeveEscortThreatLeashDistance;
        IBattleNpc? best = null;
        var bestPriority = int.MaxValue;
        var bestDistance = float.MaxValue;

        foreach (var obj in Svc.Objects)
        {
            if (obj is not IBattleNpc npc || !FateTargeting.IsAttackableEnemy(npc))
                continue;

            var targetsEscort = npc.TargetObjectId == escortId;
            var targetsPlayer = npc.TargetObjectId == playerId;
            if (!targetsEscort && !targetsPlayer)
                continue;

            var escortDistance = Vector3.DistanceSquared(escort.Position, npc.Position);
            var playerDistance = Vector3.DistanceSquared(player.Position, npc.Position);
            if (escortDistance > leashSquared && playerDistance > leashSquared)
                continue;

            var priority = targetsEscort ? 0 : 1;
            var distance = Math.Min(escortDistance, playerDistance);
            if (priority > bestPriority || priority == bestPriority && distance >= bestDistance)
                continue;

            best = npc;
            bestPriority = priority;
            bestDistance = distance;
        }

        return best;
    }
    private Vector3? ResolveLeveEscortGoal(IBattleNpc escort)
    {
        var markers = GetExactLeveMarkers(_leveContext.AutomationTarget);
        Vector3? markerGoal = null;
        var markerDistanceFromStart = 0f;
        foreach (var marker in markers)
        {
            var distanceFromStart = _leveContext.StartMarker == Vector3.Zero
                ? Vector3.DistanceSquared(escort.Position, marker)
                : NavigationGeometry.HorizontalDistanceSquared(_leveContext.StartMarker, marker);
            if (distanceFromStart <= 25f * 25f || distanceFromStart <= markerDistanceFromStart)
                continue;
            markerGoal = marker;
            markerDistanceFromStart = distanceFromStart;
        }

        Vector3? resolved = markerGoal;
        if (!resolved.HasValue && _leveContext.AutomationTarget.LeveId == BeckonEscortLeveTestId)
            resolved = BeckonEscortFallbackGoal;
        if (resolved is not Vector3 goal)
            return null;

        if (_leveContext.EscortGoal is not Vector3 previous || NavigationGeometry.HorizontalDistanceSquared(previous, goal) > 4f)
        {
            _leveContext.EscortGoal = goal;
            Service.PluginLog.Verbose($"[ZodiacBuddy/LEVE] Escort destination resolved from {(markerGoal.HasValue ? "live marker" : "fallback")}.");
        }
        return _leveContext.EscortGoal;
    }
    private unsafe bool TryBeckonLeveEscort(IBattleNpc escort)
    {
        var player = Player.Object;
        if (player == null || Vector3.Distance(player.Position, escort.Position) > LeveEscortBeckonDistance)
            return false;
        if (IsLeveEscortMoving(escort))
        {
            if (!_leveContext.EscortMovementLogged)
            {
                _leveContext.EscortMovementLogged = true;
                Service.PluginLog.Verbose("[ZodiacBuddy/LEVE] Waiting for escort to stop before /beckon.");
            }
            return false;
        }
        _leveContext.EscortMovementLogged = false;
        if (_leveContext.LastBeckonAt != DateTime.MinValue && (DateTime.Now - _leveContext.LastBeckonAt).TotalMilliseconds < LeveEscortBeckonCooldownMs)
            return false;

        var command = GetBeckonEmoteCommand();
        TargetSystem.Instance()->Target = (GameObject*)escort.Address;
        Chat.ExecuteCommand(command);
        _leveContext.LastBeckonAt = DateTime.Now;
        Service.PluginLog.Verbose($"[ZodiacBuddy/LEVE] {command} issued to '{escort.Name.TextValue}' from {Vector3.Distance(player.Position, escort.Position):F1}y.");
        return true;
    }
    private static string GetBeckonEmoteCommand()
    {
        try
        {
            var sheet = Service.DataManager.GetExcelSheet<Emote>();
            if (sheet != null && sheet.TryGetRow(8, out var emote))
            {
                var command = emote.TextCommand.ValueNullable?.Command.ExtractText().Trim();
                if (!string.IsNullOrEmpty(command))
                    return command;
            }
        }
        catch
        {
            // Fall back to /beckon.
        }

        return "/beckon";
    }
    private void ResetLeveEscortMotionTracking()
    {
        _leveContext.EscortMotionActorId = 0;
        _leveContext.EscortMotionPosition = Vector3.Zero;
        _leveContext.EscortMotionSampleAt = DateTime.MinValue;
        _leveContext.EscortLastMovedAt = DateTime.MinValue;
        _leveContext.EscortMovementLogged = false;
    }
    private void UpdateLeveEscortMotion(IBattleNpc escort)
    {
        var now = DateTime.Now;
        if (_leveContext.EscortMotionActorId != escort.GameObjectId || _leveContext.EscortMotionSampleAt == DateTime.MinValue)
        {
            _leveContext.EscortMotionActorId = escort.GameObjectId;
            _leveContext.EscortMotionPosition = escort.Position;
            _leveContext.EscortMotionSampleAt = now;
            _leveContext.EscortLastMovedAt = now;
            return;
        }

        if ((now - _leveContext.EscortMotionSampleAt).TotalMilliseconds < LeveEscortMovementSampleMs)
            return;

        var moved = NavigationGeometry.HorizontalDistanceSquared(_leveContext.EscortMotionPosition, escort.Position) >= LeveEscortMovementThreshold * LeveEscortMovementThreshold;
        _leveContext.EscortMotionPosition = escort.Position;
        _leveContext.EscortMotionSampleAt = now;
        if (moved)
            _leveContext.EscortLastMovedAt = now;
    }
    private bool IsLeveEscortMoving(IBattleNpc escort)
    {
        UpdateLeveEscortMotion(escort);
        return _leveContext.EscortLastMovedAt == DateTime.MinValue
            || (DateTime.Now - _leveContext.EscortLastMovedAt).TotalMilliseconds < LeveEscortStationarySettleMs;
    }
    private void HandleLeveObjectiveNavigationResult(AnimusNavigationResult result)
    {
        ClearLeveNavigationResult();
        if (result is not (AnimusNavigationResult.Arrived or AnimusNavigationResult.Cancelled))
            _leveContext.AutomationStatus = $"目标导航结束（{result.DisplayName()}），正在重新搜索。";
    }
    private void HandleLeveMarkerNavigationResult(AnimusNavigationResult result)
    {
        var destination = _leveContext.FieldNavigationDestination;
        ClearLeveNavigationResult();
        if (result == AnimusNavigationResult.Arrived && destination is Vector3 marker)
        {
            MarkLeveMarkerVisited(marker);
            _leveContext.NoObjectiveSince = DateTime.Now;
            return;
        }
        if (result != AnimusNavigationResult.Cancelled)
        {
            _leveContext.NextMarkerSweepAt = DateTime.Now.AddMilliseconds(LeveMarkerRetryPauseMs);
            _leveContext.AutomationStatus = $"标记导航结束（{result.DisplayName()}），稍后重新搜索。";
        }
    }
}
