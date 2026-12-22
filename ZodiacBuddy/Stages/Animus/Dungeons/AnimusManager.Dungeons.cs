using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using System;
using ZodiacBuddy.Stages.Animus.Data;

namespace ZodiacBuddy.Stages.Animus;

internal enum DungeonAutomationState
{
    Idle,
    AwaitingCompletion,
    AwaitingReturn,
    Complete,
    Failed,
    Cancelled,
}

internal partial class AnimusManager
{
    private DungeonObjectiveDefinition _dungeonAutomationTarget;
    private uint _dungeonBookId;
    private DungeonAutomationState _dungeonAutomationState = DungeonAutomationState.Idle;
    private string _dungeonAutomationStatus = "空闲";
    private const int DungeonBookCreditWaitSeconds = 10;
    private bool _dungeonAutoDutyStarted;
    private bool _dungeonEnvironmentObserved;
    private DateTime _dungeonCreditDeadline = DateTime.MinValue;

    private unsafe bool StartDungeonAutomation(DungeonObjectiveDefinition target, uint bookId, bool requireAutoDuty)
    {
        if (bookId == 0 || target.DungeonSlot is < 0 or > 2 || target.ContentsFinderConditionId == 0)
        {
            Service.PluginLog.Warning($"[ZodiacBuddy/DUNGEON] Invalid book context for '{target.Name}': book={bookId}, slot={target.DungeonSlot}, cfc={target.ContentsFinderConditionId}.");
            return false;
        }

        var relicNote = RelicNote.Instance();
        if (relicNote == null || relicNote->RelicNoteId != bookId)
        {
            Service.PluginLog.Warning($"[ZodiacBuddy/DUNGEON] Active book changed before '{target.Name}' could start.");
            return false;
        }

        if (relicNote->IsDungeonComplete(target.DungeonSlot))
        {
            Service.Plugin.PrintStepProgress($"本卷中的“{target.Name}”已完成。");
            return false;
        }

        ResetRunStateForNewCycle();
        _dungeonAutomationTarget = target;
        _dungeonBookId = bookId;
        _dungeonAutomationState = DungeonAutomationState.AwaitingCompletion;
        _dungeonAutomationStatus = $"等待完成文书中的第 {target.DungeonSlot + 1} 个副本目标。";
        _dungeonAutoDutyStarted = false;
        _dungeonEnvironmentObserved = false;
        _dungeonCreditDeadline = DateTime.MinValue;

        var territoryId = target.Position.TerritoryType.RowId;
        var autoDutyEnabled = AutoDutyIpc.Enabled;
        var autoDutyHasPath = autoDutyEnabled && AutoDutyIpc.HasPath(territoryId);
        Service.PluginLog.Verbose($"[ZodiacBuddy/DUNGEON] Starting '{target.Name}' book={bookId} slot={target.DungeonSlot} cfc={target.ContentsFinderConditionId} territory={territoryId} requireAutoDuty={requireAutoDuty} autoDutyEnabled={autoDutyEnabled} hasPath={autoDutyHasPath}.");
        if (requireAutoDuty && !autoDutyHasPath)
        {
            FailDungeonAutomation($"AutoDuty 没有可用于“{target.Name}”的路线。");
            return false;
        }

        if (autoDutyHasPath)
            _dungeonAutoDutyStarted = AutoDutyIpc.StartInstance(territoryId, AutoDutyIpc.DutyMode.UnsyncRegular, useBareMode: true);

        if (_dungeonAutoDutyStarted)
        {
            _dungeonAutomationStatus = $"AutoDuty 已启动“{target.Name}”，等待文书记录第 {target.DungeonSlot + 1} 个副本目标。";
            Service.PluginLog.Verbose($"[ZodiacBuddy/DUNGEON] AutoDuty accepted start for '{target.Name}' territory={territoryId}; awaiting duty entry and authoritative book credit.");
            AttachDungeonAutomationUpdate();
            Service.Plugin.PrintStepProgress($"AutoDuty 已使用解除限制模式启动“{target.Name}”。");
            return true;
        }

        if (requireAutoDuty)
        {
            FailDungeonAutomation($"AutoDuty 无法启动“{target.Name}”。");
            return false;
        }

        AgentContentsFinder.Instance()->OpenRegularDuty(target.ContentsFinderConditionId);
        _dungeonAutomationStatus = $"已在任务搜索器中选中“{target.Name}”，等待文书记录第 {target.DungeonSlot + 1} 个副本目标。";
        AttachDungeonAutomationUpdate();
        Service.Plugin.PrintStepProgress($"AutoDuty 不可用，已在任务搜索器中选中“{target.Name}”。");
        return true;
    }

    private void AttachDungeonAutomationUpdate()
    {
        Svc.Framework.Update -= TickDungeonAutomation;
        Svc.Framework.Update += TickDungeonAutomation;
    }

    private unsafe void TickDungeonAutomation(IFramework framework)
    {
        if (_dungeonAutomationState is not (DungeonAutomationState.AwaitingCompletion or DungeonAutomationState.AwaitingReturn))
        {
            Svc.Framework.Update -= TickDungeonAutomation;
            return;
        }

        var dungeonEnvironmentActive = IsDungeonEnvironmentActive();
        if (dungeonEnvironmentActive && !_dungeonEnvironmentObserved)
        {
            _dungeonEnvironmentObserved = true;
            Service.PluginLog.Verbose($"[ZodiacBuddy/DUNGEON] Entered duty environment for '{_dungeonAutomationTarget.Name}' territory={Service.ClientState.TerritoryType}; waiting for authoritative book credit.");
        }

        if (IsActiveBookDungeonComplete())
        {
            if (dungeonEnvironmentActive)
            {
                if (_dungeonAutomationState != DungeonAutomationState.AwaitingReturn)
                    Service.PluginLog.Verbose($"[ZodiacBuddy/DUNGEON] Authoritative book credit confirmed for '{_dungeonAutomationTarget.Name}' slot={_dungeonAutomationTarget.DungeonSlot} while still inside the duty; waiting for exit.");
                _dungeonAutomationState = DungeonAutomationState.AwaitingReturn;
                _dungeonAutomationStatus = $"“{_dungeonAutomationTarget.Name}”已计入文书，等待离开副本后继续。";
                return;
            }

            CompleteDungeonAutomation();
            return;
        }

        if (dungeonEnvironmentActive)
            return;

        var relicNote = RelicNote.Instance();
        if (relicNote != null && relicNote->RelicNoteId != _dungeonBookId)
        {
            FailDungeonAutomation($"“{_dungeonAutomationTarget.Name}”尚未计入文书，当前文书已更换。");
            return;
        }

        if (!_dungeonAutoDutyStarted || !AutoDutyIpc.IsStopped())
        {
            _dungeonCreditDeadline = DateTime.MinValue;
            return;
        }

        if (_dungeonCreditDeadline == DateTime.MinValue)
        {
            _dungeonCreditDeadline = DateTime.Now.AddSeconds(DungeonBookCreditWaitSeconds);
            _dungeonAutomationStatus = $"AutoDuty 已停止，等待文书记录第 {_dungeonAutomationTarget.DungeonSlot + 1} 个副本目标。";
            Service.PluginLog.Verbose($"[ZodiacBuddy/DUNGEON] AutoDuty stopped for '{_dungeonAutomationTarget.Name}' outside the duty; waiting up to {DungeonBookCreditWaitSeconds}s for authoritative book credit.");
            return;
        }

        if (DateTime.Now >= _dungeonCreditDeadline)
            FailDungeonAutomation($"AutoDuty 已停止，{DungeonBookCreditWaitSeconds} 秒后“{_dungeonAutomationTarget.Name}”仍未计入文书。");
    }

    private unsafe bool IsActiveBookDungeonComplete()
    {
        if (_dungeonBookId == 0 || _dungeonAutomationTarget.DungeonSlot is < 0 or > 2)
            return false;

        var relicNote = RelicNote.Instance();
        return relicNote != null
            && relicNote->RelicNoteId == _dungeonBookId
            && relicNote->IsDungeonComplete(_dungeonAutomationTarget.DungeonSlot);
    }

    private bool IsDungeonEnvironmentActive()
    {
        if (_dungeonAutomationTarget.ContentsFinderConditionId == 0)
            return false;

        return Svc.Condition[ConditionFlag.BetweenAreas]
            || Svc.Condition[ConditionFlag.BetweenAreas51]
            || Svc.Condition[ConditionFlag.BoundByDuty]
            || Service.ClientState.TerritoryType == _dungeonAutomationTarget.Position.TerritoryType.RowId;
    }

    private void CompleteDungeonAutomation()
    {
        Svc.Framework.Update -= TickDungeonAutomation;
        _dungeonAutomationState = DungeonAutomationState.Complete;
        _dungeonAutomationStatus = $"“{_dungeonAutomationTarget.Name}”已计入文书。";
        _dungeonAutoDutyStarted = false;
        _dungeonEnvironmentObserved = false;
        _dungeonCreditDeadline = DateTime.MinValue;
        Service.PluginLog.Verbose($"[ZodiacBuddy/DUNGEON] {_dungeonAutomationStatus}");
        Service.Plugin.PrintStepProgress(_dungeonAutomationStatus);
    }

    private void FailDungeonAutomation(string message)
    {
        Svc.Framework.Update -= TickDungeonAutomation;
        _dungeonAutomationState = DungeonAutomationState.Failed;
        _dungeonAutomationStatus = message;
        _dungeonAutoDutyStarted = false;
        _dungeonEnvironmentObserved = false;
        _dungeonCreditDeadline = DateTime.MinValue;
        Service.PluginLog.Warning($"[ZodiacBuddy/DUNGEON] {message}");
    }

    private void StopDungeonAutomationState(bool cancelled)
    {
        Svc.Framework.Update -= TickDungeonAutomation;
        if (cancelled && (_dungeonAutomationState == DungeonAutomationState.AwaitingCompletion || _dungeonAutomationState == DungeonAutomationState.AwaitingReturn))
        {
            _dungeonAutomationState = DungeonAutomationState.Cancelled;
            _dungeonAutomationStatus = "已取消自动执行副本。";
        }

        _dungeonAutomationTarget = default;
        _dungeonBookId = 0;
        _dungeonAutoDutyStarted = false;
        _dungeonEnvironmentObserved = false;
        _dungeonCreditDeadline = DateTime.MinValue;
    }
}
