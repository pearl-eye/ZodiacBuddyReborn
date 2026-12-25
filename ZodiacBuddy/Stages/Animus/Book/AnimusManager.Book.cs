using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using System;
using System.Collections.Generic;
using System.Linq;
using ZodiacBuddy.Stages.Animus.Data;
using ZodiacBuddy.Systems.Fates;
using ZodiacBuddy.Systems.Leves;

namespace ZodiacBuddy.Stages.Animus;

internal enum BookAutomationState
{
    Idle,
    Running,
    Completed,
    Failed,
    Cancelled,
}

internal enum BookObjectiveKind
{
    None,
    Enemy,
    Dungeon,
    Fate,
    Leve,
    BookExchange,
}

internal readonly record struct BookAutomationSnapshot(
    BookAutomationState State,
    uint BookId,
    string BookName,
    BookObjectiveKind CurrentObjectiveKind,
    string CurrentObjective,
    string Status,
    int CompletedObjectives,
    int TotalObjectives);

internal partial class AnimusManager
{
    private const int BookEnemyBatchSize = 2;
    private const int BookFateTerritoryDwellSeconds = 600;

    private readonly BookAutomationCoordinator _bookCoordinator = new(BookEnemyBatchSize, BookFateTerritoryDwellSeconds);
    private BookPlannerState _bookState => _bookCoordinator.State;

    internal BookAutomationSnapshot GetBookAutomationSnapshot()
        => new(
            _bookState.AutomationState,
            _bookState.AutomationBookId,
            _bookState.AutomationBookName,
            _bookState.CurrentObjectiveKind,
            GetCurrentBookObjectiveLabel(),
            _bookState.AutomationStatus,
            _bookState.CompletedObjectives,
            _bookState.TotalObjectives);

    internal unsafe bool StartBookAutomation()
    {
        if (_bookState.AutomationState == BookAutomationState.Running)
            return false;

        StopFateGrindingInternal(true);

        if (!Service.Configuration.IsAtmaManagerEnabled)
        {
            ZodiacBuddyPlugin.PrintError("请先勾选“启用黄道文书助手”，再开始自动执行文书。");
            return false;
        }

        if (!Svc.ClientState.IsLoggedIn || IsBookAutomationTransitionBlocked())
        {
            ZodiacBuddyPlugin.PrintError("请登录游戏，待副本或区域切换结束后再开始执行文书。");
            return false;
        }

        var relicNote = RelicNote.Instance();
        if (relicNote == null || relicNote->RelicNoteId == 0)
        {
            if (Service.Configuration.AutoExchangeBraveBook)
            {
                _bookState.AutomationBookId = 0;
                _bookState.AutomationBookName = "黄道十二文书";
                _bookState.TotalObjectives = 0;
                _bookState.CompletedObjectives = 0;
                return BeginBookExchangeObjective(0, false, "当前未持有黄道文书，准备前往摩杜纳领取下一卷。", advanceImmediately: true);
            }

            ZodiacBuddyPlugin.PrintError("未找到当前持有的黄道文书。");
            return false;
        }

        var bookId = relicNote->RelicNoteId;
        if (!BraveBook.TryGetValue(bookId, out var book))
        {
            ZodiacBuddyPlugin.PrintError($"找不到编号为 {bookId} 的黄道文书数据。");
            return false;
        }

        if (_dungeonAutoDutyStarted && !AutoDutyIpc.IsStopped())
            AutoDutyIpc.Stop();
        CancelActiveRun();
        _bookState.AutomationBookId = bookId;
        _bookState.AutomationBookName = book.Name;
        _bookState.CurrentObjectiveKind = BookObjectiveKind.None;
        _bookState.CurrentObjective = null;
        _bookState.TotalObjectives = CountBookObjectives(book);
        _bookState.CompletedObjectives = CountCompletedBookObjectives(relicNote, book);
        _bookCoordinator.Reset(relicNote, book);

        if (_bookState.TotalObjectives > 0 && _bookState.CompletedObjectives >= _bookState.TotalObjectives)
        {
            if (Service.Configuration.AutoExchangeBraveBook)
            {
                Service.PluginLog.Verbose($"[ZodiacBuddy/BOOK] bookId={bookId} name='{book.Name}' is already complete ({_bookState.CompletedObjectives}/{_bookState.TotalObjectives}); starting automatic book exchange.");
                return BeginBookExchangeObjective(bookId, true, $"{book.Name}已完成，准备前往摩杜纳兑换下一卷黄道文书。", advanceImmediately: true);
            }

            _bookState.AutomationState = BookAutomationState.Completed;
            _bookState.AutomationStatus = $"{book.Name}已完成。";
            Service.PluginLog.Verbose($"[ZodiacBuddy/BOOK] bookId={bookId} name='{book.Name}' is already complete ({_bookState.CompletedObjectives}/{_bookState.TotalObjectives}).");
            Service.Plugin.PrintStepProgress(_bookState.AutomationStatus);
            return true;
        }

        _bookState.AutomationState = BookAutomationState.Running;
        _bookState.AutomationStatus = $"开始执行{book.Name}，已完成 {_bookState.CompletedObjectives}/{_bookState.TotalObjectives} 项。";
        LogBookProgressSnapshot(relicNote, book, "start");
        LogBookSlotSnapshot(relicNote, book);
        Service.Plugin.PrintStepProgress(_bookState.AutomationStatus);
        Svc.Framework.Update -= TickBookAutomation;
        Svc.Framework.Update += TickBookAutomation;
        AdvanceBookAutomation();
        return _bookState.AutomationState is BookAutomationState.Running or BookAutomationState.Completed;
    }

    internal void CancelBookAutomation()
    {
        if (_bookState.AutomationState != BookAutomationState.Running)
            return;

        FinishBookAutomation(BookAutomationState.Cancelled, "已停止自动执行文书。", true);
    }

    private void CancelBookAutomationForManualObjective()
    {
        if (_bookState.AutomationState != BookAutomationState.Running)
            return;

        Svc.Framework.Update -= TickBookAutomation;
        StopBookFateGrinding("已手动选择文书目标", true);
        if (_bookState.CurrentObjectiveKind == BookObjectiveKind.Dungeon && _dungeonAutoDutyStarted && !AutoDutyIpc.IsStopped())
            AutoDutyIpc.Stop();
        CancelActiveRun();
        _bookState.AutomationState = BookAutomationState.Cancelled;
        _bookState.AutomationStatus = "已手动选择目标，停止自动执行文书。";
        _bookState.CurrentObjectiveKind = BookObjectiveKind.None;
        _bookState.CurrentObjective = null;
        _bookState.CurrentFateProbe = false;
        _bookState.CurrentLeveReroll = false;
        Service.PluginLog.Verbose("[ZodiacBuddy/BOOK] Automatic book sequencing stopped because the user selected an objective manually.");
    }

    private bool BeginBookExchangeObjective(uint previousBookId, bool previousBookWasComplete, string startMessage, bool advanceImmediately)
    {
        if (_dungeonAutoDutyStarted && !AutoDutyIpc.IsStopped())
            AutoDutyIpc.Stop();

        StopBookFateGrinding("开始自动领书", true);
        _bookState.CurrentObjectiveKind = BookObjectiveKind.BookExchange;
        _bookState.CurrentObjective = null;
        _bookState.CurrentFateProbe = false;
        _bookState.CurrentLeveReroll = false;
        _bookState.FateTerritoryDwellUntil = DateTime.MinValue;
        _bookState.AutomationState = BookAutomationState.Running;
        _bookState.AutomationStatus = startMessage;

        if (!StartBookExchange(previousBookId, previousBookWasComplete))
        {
            var reason = string.IsNullOrWhiteSpace(_bookExchangeFailureReason)
                ? "无法开始自动领取黄道文书。"
                : _bookExchangeFailureReason;
            StopBookExchangeState(false);
            FailBookAutomation(reason);
            return false;
        }

        Service.Plugin.PrintStepProgress(startMessage);
        Svc.Framework.Update -= TickBookAutomation;
        Svc.Framework.Update += TickBookAutomation;
        if (advanceImmediately)
            AdvanceBookAutomation();
        return _bookState.AutomationState is BookAutomationState.Running or BookAutomationState.Completed;
    }

    private void TickBookAutomation(IFramework framework)
        => AdvanceBookAutomation();

    private void ClearCurrentBookObjective()
    {
        _bookState.CurrentObjectiveKind = BookObjectiveKind.None;
        _bookState.CurrentObjective = null;
        _bookState.CurrentFateProbe = false;
        _bookState.CurrentLeveReroll = false;
    }

    private bool DispatchCurrentBookObjective()
    {
        return (_bookState.CurrentObjectiveKind, _bookState.CurrentObjective) switch
        {
            (BookObjectiveKind.Enemy, EnemyObjectiveDefinition target)
                => StartEnemyAutomation(target, _bookState.AutomationBookId),
            (BookObjectiveKind.Dungeon, DungeonObjectiveDefinition target)
                => StartDungeonAutomation(target, _bookState.AutomationBookId, true),
            (BookObjectiveKind.Fate, FateObjectiveDefinition target)
                => StartBookFateObjective(target),
            (BookObjectiveKind.Leve, LeveObjectiveDefinition target)
                => StartLeveAutomation(
                    target,
                    _bookState.CurrentLeveReroll ? 0 : _bookState.AutomationBookId,
                    false,
                    allowUnavailableReturn: true,
                    rerollMode: _bookState.CurrentLeveReroll,
                    drivenByBookPlanner: true),
            _ => false,
        };
    }

    private bool StartBookFateObjective(FateObjectiveDefinition target)
    {
        StartFateAutomation(target, _bookState.AutomationBookId, false, _bookState.CurrentFateProbe);
        return _fateAutomation.State != FateAutomationState.Failed;
    }

    private bool CanAdvancePastCurrentBookObjective()
    {
        return _bookState.CurrentObjectiveKind switch
        {
            BookObjectiveKind.Enemy => IsCompletedEnemyObjectiveReadyForPlannerRelease(),
            BookObjectiveKind.Dungeon => _dungeonAutomationState == DungeonAutomationState.Complete,
            BookObjectiveKind.Fate => _fateAutomation.State is FateAutomationState.Completed or FateAutomationState.Unavailable or FateAutomationState.RetryLater or FateAutomationState.Failed or FateAutomationState.Preempted or FateAutomationState.Cancelled,
            BookObjectiveKind.Leve => _leveAutomation.State is LeveAutomationState.Complete or LeveAutomationState.Unavailable or LeveAutomationState.Failed or LeveAutomationState.Idle,
            _ => true,
        };
    }

    private bool HasCurrentBookObjectiveFailed()
    {
        return _bookState.CurrentObjectiveKind switch
        {
            BookObjectiveKind.Enemy => _enemyAutomationFailed || !_automationRun.HasActiveRun,
            BookObjectiveKind.Dungeon => _dungeonAutomationState is DungeonAutomationState.Failed or DungeonAutomationState.Cancelled,
            BookObjectiveKind.Fate => _fateAutomation.State is FateAutomationState.Failed or FateAutomationState.Preempted or FateAutomationState.Cancelled,
            BookObjectiveKind.Leve => _leveAutomation.State is LeveAutomationState.Failed or LeveAutomationState.Idle,
            _ => true,
        };
    }

    private unsafe bool IsBookObjectiveComplete(RelicNote* relicNote, BookObjectiveKind kind, IBraveObjectiveDefinition target)
    {
        return (kind, target) switch
        {
            (BookObjectiveKind.Enemy, EnemyObjectiveDefinition enemy)
                => enemy.MonsterSlot is >= 0 and <= 9 && relicNote->GetMonsterProgress(enemy.MonsterSlot) >= 3,
            (BookObjectiveKind.Dungeon, DungeonObjectiveDefinition dungeon)
                => dungeon.DungeonSlot is >= 0 and <= 2 && relicNote->IsDungeonComplete(dungeon.DungeonSlot),
            (BookObjectiveKind.Fate, FateObjectiveDefinition fate)
                => fate.FateSlot is >= 0 and <= 2 && relicNote->IsFateComplete(fate.FateSlot),
            (BookObjectiveKind.Leve, LeveObjectiveDefinition leve)
                => leve.LeveSlot is >= 0 and <= 2 && relicNote->IsLeveComplete(leve.LeveSlot),
            _ => false,
        };
    }

    private bool IsBookAutomationTransitionBlocked()
        => Svc.Condition[ConditionFlag.BetweenAreas]
            || Svc.Condition[ConditionFlag.BetweenAreas51]
            || Svc.Condition[ConditionFlag.BoundByDuty];

    private void FailBookAutomation(string message)
        => FinishBookAutomation(BookAutomationState.Failed, message, true);

    private void FinishBookAutomation(BookAutomationState state, string status, bool cancelObjective)
    {
        Svc.Framework.Update -= TickBookAutomation;
        StopBookFateGrinding("文书执行结束", cancelObjective);

        if (cancelObjective)
        {
            if (_bookState.CurrentObjectiveKind == BookObjectiveKind.Dungeon && _dungeonAutoDutyStarted && !AutoDutyIpc.IsStopped())
                AutoDutyIpc.Stop();
            CancelActiveRun();
        }

        _bookState.AutomationState = state;
        _bookState.AutomationStatus = status;
        ClearCurrentBookObjective();
        _bookState.FateTerritoryDwellUntil = DateTime.MinValue;

        if (state == BookAutomationState.Completed)
        {
            Service.PluginLog.Verbose($"[ZodiacBuddy/BOOK] {status} completed={_bookState.CompletedObjectives}/{_bookState.TotalObjectives}.");
            Service.Plugin.PrintStepProgress(status);
        }
        else if (state == BookAutomationState.Failed)
        {
            Service.PluginLog.Warning($"[ZodiacBuddy/BOOK] {status}");
            ZodiacBuddyPlugin.PrintError(status);
        }
        else if (state == BookAutomationState.Cancelled)
        {
            Service.PluginLog.Verbose($"[ZodiacBuddy/BOOK] {status}");
            Service.Plugin.PrintStepProgress(status);
        }
    }
}
