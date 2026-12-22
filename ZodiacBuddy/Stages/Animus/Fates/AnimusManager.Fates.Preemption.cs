using Dalamud.Game.ClientState.Conditions;
using ECommons.DalamudServices;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Fate;
using System;
using System.Numerics;
using ZodiacBuddy.Stages.Animus.Data;
using ZodiacBuddy.Systems.Fates;
using DalamudFateState = Dalamud.Game.ClientState.Fates.FateState;

namespace ZodiacBuddy.Stages.Animus;

internal partial class AnimusManager
{
    private const int FatePreemptionUnsyncRetryMs = 1500;
    private const int FatePreemptionUnsyncMaxAttempts = 3;

    private bool RequestFatePreemption(string status)
    {
        if (_fateAutomation.IsTerminal)
            return true;
        if (!_fateContext.Request.IsFiller)
            return false;
        if (_fateContext.FinishFillerBeforeYield)
            return false;
        if (_fateContext.AutomationState == FateAutomationState.ClearingAggro
            && _fateContext.PostCombatOutcome == FatePostCombatOutcome.Preempted)
            return false;
        if (_fateContext.PreemptionPending
            || _fateContext.AutomationState is FateAutomationState.PreemptionUnsync or FateAutomationState.PreemptionEgress)
            return false;

        StopFateOwnedNavigation();
        _advancedUnstuck.Cancel();
        StopUnstuckMonitoring();
        _restartNavigation = null;
        _fatePreemptionEgress.Reset();
        ReleaseFateTacticalMovement();
        RequestFateRotationSolverStop("preempting an experimental filler for higher-priority FATE work");
        _fateCombatTargets.Reset();
        _fateCombatEngagement.Reset();
        ClearFatePreemptionTarget();
        _fateContext.CombatTargetId = 0;
        _fateContext.IncidentalAggroTargetId = 0;
        _fateContext.InteractionTargetId = 0;
        _fateContext.StarterObjectId = 0;
        _fateContext.EscortAnchorId = 0;
        _fateContext.DefendAnchorId = 0;
        _fateContext.NavigationActive = false;
        _fateContext.NavigationDestination = null;
        _fateContext.NavigationIntent = FateNavigationIntent.None;
        _fateContext.PostCombatOutcome = FatePostCombatOutcome.None;
        _fateContext.DeferredTerminalStatus = string.Empty;

        var fillerId = _fateContext.Request.FateId;
        if (!TryGetFate(fillerId, out var filler)
            || filler.Position == Vector3.Zero
            || filler.Radius <= 0f)
        {
            Service.PluginLog.Warning($"[ZodiacBuddy/FATE] Cannot safely egress filler {fillerId}; live geometry is unavailable.");
            if (!Svc.Condition[ConditionFlag.InCombat])
            {
                PreemptFateAutomation(status);
                return true;
            }

            _fateContext.ResidualAggroOrigin = Player.Object?.Position;
            _fateContext.ResidualLoggedTargetId = 0;
            ResetResidualAggroDiagnostics();
            _fateContext.PostCombatOutcome = FatePostCombatOutcome.Preempted;
            _fateContext.DeferredTerminalStatus = $"{status} 撤离前任务区域已消失，已清理残余敌人，可以切换任务。";
            _fateContext.AutomationState = FateAutomationState.ClearingAggro;
            _fateContext.AutomationStatus = "文书目标已出现，当前任务区域已消失。清理阻碍移动的敌人后切换任务。";
            return false;
        }

        _fateContext.PreemptionPending = true;
        _fateContext.PreemptionReason = status;
        _fateContext.PreemptionFateId = fillerId;
        _fateContext.PreemptionFateCenter = filler.Position;
        _fateContext.PreemptionFateRadius = filler.Radius;
        _fateContext.PreemptionUnsyncAttempts = 0;
        _fateContext.PreemptionUnsyncNextAttemptAt = DateTime.MinValue;
        _fateContext.AutomationState = FateAutomationState.PreemptionUnsync;
        _fateContext.AutomationStatus = $"文书目标已出现，正在退出“{FateMetadata.GetName(fillerId)}”并解除等级同步。";
        Service.PluginLog.Verbose($"[ZodiacBuddy/FATE] Preempting filler {fillerId}; preparing unsync and safe egress.");
        return false;
    }

    private void TickFatePreemption()
    {
        if (!_fateContext.PreemptionPending)
            return;

        switch (_fateContext.AutomationState)
        {
            case FateAutomationState.PreemptionUnsync:
                TickFatePreemptionUnsync();
                return;
            case FateAutomationState.PreemptionEgress:
                TickFatePreemptionEgress();
                return;
        }
    }

    private unsafe void TickFatePreemptionUnsync()
    {
        var player = Player.Object;
        if (player == null)
            return;

        ReleaseFateTacticalMovement();
        ClearFatePreemptionTarget();

        if (_fateRotationSolver.IsOwned || _fateRotationSolver.HasPendingStop)
        {
            _fateContext.AutomationStatus = "正在等待 RotationSolverReborn 完全停止，再解除等级同步。";
            return;
        }

        var manager = FateManager.Instance();
        if (manager == null)
        {
            FallBackToFinishPreemptedFiller("解除等级同步时无法访问危命任务管理器。");
            return;
        }

        var fillerId = _fateContext.PreemptionFateId;
        if (manager->SyncedFateId == fillerId)
        {
            var now = DateTime.Now;
            if (now < _fateContext.PreemptionUnsyncNextAttemptAt)
                return;

            if (_fateContext.PreemptionUnsyncAttempts >= FatePreemptionUnsyncMaxAttempts)
            {
                FallBackToFinishPreemptedFiller($"尝试 {FatePreemptionUnsyncMaxAttempts} 次后，危命任务（{fillerId}）的等级同步仍未解除。");
                return;
            }

            if (!CanAct || Svc.Condition[ConditionFlag.Casting] || Svc.Condition[ConditionFlag.Casting87])
            {
                _fateContext.AutomationStatus = $"等待可以行动后解除“{FateMetadata.GetName(fillerId)}”（{fillerId}）的等级同步。";
                return;
            }

            ++_fateContext.PreemptionUnsyncAttempts;
            _fateContext.PreemptionUnsyncNextAttemptAt = now.AddMilliseconds(FatePreemptionUnsyncRetryMs);
            manager->LevelSync();
            _fateContext.AutomationStatus = $"准备撤离，正在解除“{FateMetadata.GetName(fillerId)}”（{fillerId}）的等级同步（{_fateContext.PreemptionUnsyncAttempts}/{FatePreemptionUnsyncMaxAttempts}）。";
            Service.PluginLog.Verbose($"[ZodiacBuddy/FATE] Unsync requested for filler {fillerId}, attempt {_fateContext.PreemptionUnsyncAttempts}/{FatePreemptionUnsyncMaxAttempts}.");
            return;
        }

        if (!Svc.Condition[ConditionFlag.InCombat])
        {
            CompleteSafeFillerPreemption("已解除等级同步，当前未处于战斗中，无需撤离。");
            return;
        }

        _fatePreemptionEgress.Begin(_fateContext.PreemptionFateCenter, _fateContext.PreemptionFateRadius);
        _fateContext.AutomationState = FateAutomationState.PreemptionEgress;
        _fateContext.AutomationStatus = $"已解除等级同步，vnav 正在撤离“{FateMetadata.GetName(fillerId)}”，自动战斗保持关闭。";
        Service.PluginLog.Verbose($"[ZodiacBuddy/FATE] Filler {fillerId} unsynced; beginning safe egress.");
    }

    private void TickFatePreemptionEgress()
    {
        var player = Player.Object;
        if (player == null)
            return;

        ReleaseFateTacticalMovement();
        ClearFatePreemptionTarget();

        var outcome = _fatePreemptionEgress.Tick(player.Position, Svc.Condition[ConditionFlag.InCombat]);
        if (outcome == FateEgressOutcome.Safe)
        {
            CompleteSafeFillerPreemption("vnav 已抵达任务范围外的安全地点，战斗已结束。");
            return;
        }

        if (outcome == FateEgressOutcome.Failed)
        {
            FallBackToFinishPreemptedFiller(_fatePreemptionEgress.Status);
            return;
        }

        _fateContext.AutomationStatus = $"文书目标已出现。{_fatePreemptionEgress.Status} 撤离前保持关闭自动战斗。";
    }

    private void CompleteSafeFillerPreemption(string detail)
    {
        var reason = _fateContext.PreemptionReason;
        var fillerId = _fateContext.PreemptionFateId;
        _fatePreemptionEgress.Reset();
        ClearFatePreemptionState();
        var status = string.IsNullOrWhiteSpace(reason)
            ? $"已安全撤离“{FateMetadata.GetName(fillerId)}”（{fillerId}），切换到优先任务。"
            : $"{reason} {detail}";
        PreemptFateAutomation(status);
    }

    private void FallBackToFinishPreemptedFiller(string reason)
    {
        var fillerId = _fateContext.PreemptionFateId != 0 ? _fateContext.PreemptionFateId : _fateContext.Request.FateId;
        _fatePreemptionEgress.Reset();
        StopFateOwnedNavigation();
        ReleaseFateTacticalMovement();
        RequestFateRotationSolverStop("filler egress failed; returning control to the normal filler executor");
        ClearFatePreemptionTarget();
        ClearFatePreemptionState();

        if (TryGetFate(fillerId, out var filler)
            && filler.State is DalamudFateState.Running or DalamudFateState.Preparing)
        {
            _fateContext.FinishFillerBeforeYield = true;
            _fateObstacleMaps.Reset();
            _fateContext.WorkingFateId = 0;
            _fateContext.WorkingFateIsPrerequisite = false;
            _fateContext.WorkingFateObservedPreparing = false;
            _fateContext.WorkingFateObservedRunning = false;
            _fateContext.WorkingFateCompletionObserved = false;
            _fateContext.WorkingFateMissingSince = DateTime.MinValue;
            _fateContext.CombatTargetId = 0;
            _fateContext.IncidentalAggroTargetId = 0;
            _fateContext.InteractionTargetId = 0;
            _fateContext.NavigationActive = false;
            _fateContext.NavigationDestination = null;
            _fateContext.NavigationIntent = FateNavigationIntent.None;
            _fateContext.FillerStartDeadline = DateTime.MinValue;
            _fateContext.AutomationState = FateAutomationState.Resolving;
            _fateContext.AutomationStatus = $"无法安全撤离“{FateMetadata.GetName(fillerId)}”（{fillerId}），完成后再切换到文书目标。{reason}";
            Service.PluginLog.Warning($"[ZodiacBuddy/FATE] Egress failed for filler {fillerId}; resuming it: {reason}");
            return;
        }

        if (!Svc.Condition[ConditionFlag.InCombat])
        {
            PreemptFateAutomation($"“{FateMetadata.GetName(fillerId)}”（{fillerId}）已消失，战斗已结束，可以继续文书任务。");
            return;
        }

        _fateContext.ResidualAggroOrigin = Player.Object?.Position;
        _fateContext.ResidualLoggedTargetId = 0;
        ResetResidualAggroDiagnostics();
        _fateContext.PostCombatOutcome = FatePostCombatOutcome.Preempted;
        _fateContext.DeferredTerminalStatus = $"切换时“{FateMetadata.GetName(fillerId)}”（{fillerId}）已消失，已清理阻碍移动的敌人。";
        _fateContext.AutomationState = FateAutomationState.ClearingAggro;
        _fateContext.AutomationStatus = "撤离时任务已结束，清理阻碍移动的敌人后前往文书目标。";
        Service.PluginLog.Warning($"[ZodiacBuddy/FATE] Filler {fillerId} vanished during egress; clearing residual combat.");
    }

    private void ClearFatePreemptionState()
    {
        _fateContext.PreemptionPending = false;
        _fateContext.PreemptionReason = string.Empty;
        _fateContext.PreemptionFateId = 0;
        _fateContext.PreemptionFateCenter = default;
        _fateContext.PreemptionFateRadius = 0f;
        _fateContext.PreemptionUnsyncNextAttemptAt = DateTime.MinValue;
        _fateContext.PreemptionUnsyncAttempts = 0;
    }

    private static unsafe void ClearFatePreemptionTarget()
    {
        var targetSystem = TargetSystem.Instance();
        if (targetSystem != null)
            targetSystem->Target = null;
    }
}
