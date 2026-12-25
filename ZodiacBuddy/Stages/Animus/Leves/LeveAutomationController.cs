using System;
using System.Numerics;
using ZodiacBuddy.Stages.Animus.Data;
using ZodiacBuddy.Systems.Combat;
using ZodiacBuddy.Systems.Leves;

namespace ZodiacBuddy.Stages.Animus;

internal sealed class LeveAutomationController
{
    internal LeveAutomationContext Context { get; } = new();
    internal RotationSolverLease RotationSolver { get; } = new();

    internal LeveAutomationState State => Context.AutomationState;
    internal string Status => Context.AutomationStatus;

    internal LeveAutomationSnapshot Snapshot
        => new(
            Context.AutomationState,
            Context.AutomationTarget.LeveId,
            Context.AutomationTarget.Name ?? string.Empty,
            Context.AutomationStatus,
            Context.VisitedMarkers.Count,
            Context.CombatTargetId,
            RotationSolver.IsOwned);

    internal bool IsTerminal
        => Context.AutomationState is LeveAutomationState.Idle
            or LeveAutomationState.Complete
            or LeveAutomationState.Unavailable
            or LeveAutomationState.Failed;

    internal void Begin(LeveObjectiveDefinition target, long runId, uint bookId, bool debugMode, bool rerollMode, bool allowUnavailableReturn, string issuerName, bool drivenByBookPlanner = false)
    {
        Context.AutomationTarget = target;
        Context.AutomationRunId = runId;
        Context.BookId = bookId;
        Context.DrivenByBookPlanner = drivenByBookPlanner;
        Context.DebugMode = debugMode;
        Context.RerollMode = rerollMode;
        Context.AllowUnavailableReturn = allowUnavailableReturn;
        Context.CreditDeadline = DateTime.MinValue;
        Context.AutomationState = LeveAutomationState.TravelingToIssuer;
        Context.AutomationStatus = $"正在前往{issuerName}处。";
        ResetExecutionState();
    }

    internal void Reset()
    {
        Context.AutomationTarget = default;
        Context.AutomationRunId = 0;
        Context.BookId = 0;
        Context.DrivenByBookPlanner = false;
        Context.DebugMode = false;
        Context.RerollMode = false;
        Context.AllowUnavailableReturn = false;
        Context.CreditDeadline = DateTime.MinValue;
        Context.AutomationState = LeveAutomationState.Idle;
        Context.AutomationStatus = "空闲";
        ResetExecutionState();
    }

    internal void BeginActive(string profileName)
    {
        ResetAcceptanceState();
        Context.AutomationState = LeveAutomationState.Active;
        Context.AutomationStatus = $"已开始理符任务，正在执行{profileName}。";
        Context.VisitedMarkers.Clear();
        Context.NoObjectiveSince = DateTime.Now;
        Context.NextMarkerSweepAt = DateTime.MinValue;
        Context.CombatTargetId = 0;
        Context.FieldNavigationDestination = null;
        Context.EscortActorId = 0;
        Context.EscortGoal = null;
        Context.LastBeckonAt = DateTime.MinValue;
        Context.EscortFinishReachedAt = DateTime.MinValue;
        Context.EscortLeadNavigationActive = false;
        Context.LastParchmentReadAt = DateTime.MinValue;
        Context.LastEventItemUseAt = DateTime.MinValue;
        Context.TimedCullWaiting = false;
        Context.TimedCullTodoSnapshot = string.Empty;
    }


    internal string Complete()
    {
        ResetAcceptanceState();
        Context.AutomationRunId = 0;
        Context.AutomationState = LeveAutomationState.Complete;
        Context.AutomationStatus = Context.DebugMode
            ? $"理符任务（编号 {Context.AutomationTarget.LeveId}）已完成，报酬已领取。"
            : Context.RerollMode
                ? $"已完成“{Context.AutomationTarget.Name}”，理符列表已刷新。"
                : $"“{Context.AutomationTarget.Name}”已计入文书。";
        return Context.AutomationStatus;
    }

    internal void Fail(string message)
    {
        ResetAcceptanceState();
        Context.AutomationRunId = 0;
        Context.AutomationState = LeveAutomationState.Failed;
        Context.AutomationStatus = message;
    }

    private void ResetAcceptanceState()
    {
        Context.AcceptRequestedAt = DateTime.MinValue;
        Context.AcceptConfirmClicked = false;
        Context.PendingFailureMessage = string.Empty;
        Context.FailureCloseStartedAt = DateTime.MinValue;
        Context.AllowanceExhaustedNotified = false;
        Context.AllowanceExhaustedRunId = 0;
        Context.AllowanceExhaustedChatText = string.Empty;
    }

    private void ResetExecutionState()
    {
        ResetAcceptanceState();
        Context.VisitedMarkers.Clear();
        Context.NoObjectiveSince = DateTime.MinValue;
        Context.NextMarkerSweepAt = DateTime.MinValue;
        Context.CombatTargetId = 0;
        Context.FieldNavigationDestination = null;
        Context.AcquireCompletedAt = DateTime.MinValue;
        Context.InitiateRequestedAt = DateTime.MinValue;
        Context.RewardCompletedAt = DateTime.MinValue;
        Context.EscortActorId = 0;
        Context.StartMarker = Vector3.Zero;
        Context.EscortGoal = null;
        Context.LastBeckonAt = DateTime.MinValue;
        Context.EscortFinishReachedAt = DateTime.MinValue;
        Context.EscortMotionActorId = 0;
        Context.EscortMotionPosition = Vector3.Zero;
        Context.EscortMotionSampleAt = DateTime.MinValue;
        Context.EscortLastMovedAt = DateTime.MinValue;
        Context.EscortMovementLogged = false;
        Context.EscortLeadNavigationActive = false;
        Context.StartAwaitingDismount = false;
        Context.StartDismountRequestedAt = DateTime.MinValue;
        Context.StartLandingRecoveryAttempts = 0;
        Context.IssuerDismountRequestedAt = DateTime.MinValue;
        Context.IssuerLandingRecoveryAttempts = 0;
        Context.LastParchmentReadAt = DateTime.MinValue;
        Context.LastEventItemUseAt = DateTime.MinValue;
        Context.LurePrimeObjectId = 0;
        Context.LurePrimeInRangeAt = DateTime.MinValue;
        Context.TimedCullWaiting = false;
        Context.TimedCullTodoSnapshot = string.Empty;
    }
}
