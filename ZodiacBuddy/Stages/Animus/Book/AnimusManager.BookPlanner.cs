using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using System;
using ZodiacBuddy.Stages.Animus.Data;
using ZodiacBuddy.Systems.Fates;
using ZodiacBuddy.Systems.Leves;

namespace ZodiacBuddy.Stages.Animus;

internal partial class AnimusManager
{
    private unsafe void AdvanceBookAutomation()
    {
        if (_bookState.AutomationState != BookAutomationState.Running)
            return;

        if (!Service.Configuration.IsAtmaManagerEnabled)
        {
            FailBookAutomation("黄道文书助手已关闭，停止自动执行文书。");
            return;
        }

        if (!Svc.ClientState.IsLoggedIn)
            return;

        if (_bookState.CurrentObjectiveKind == BookObjectiveKind.BookExchange)
        {
            HandleBookExchangeObjective();
            return;
        }

        if (IsBookAutomationTransitionBlocked())
            return;

        var relicNote = RelicNote.Instance();
        if (relicNote == null)
            return;

        if (relicNote->RelicNoteId != _bookState.AutomationBookId)
        {
            if (_bookState.CurrentObjectiveKind == BookObjectiveKind.Dungeon && IsDungeonEnvironmentActive())
                return;

            if (relicNote->RelicNoteId == 0
                && Service.Configuration.AutoExchangeBraveBook
                && IsCompletedBookClearedByServer())
            {
                var previousBookId = _bookState.AutomationBookId;
                var previousBookName = string.IsNullOrWhiteSpace(_bookState.AutomationBookName) ? "当前黄道文书" : _bookState.AutomationBookName;
                _bookState.CompletedObjectives = _bookState.TotalObjectives;
                Service.PluginLog.Verbose($"[ZodiacBuddy/BOOK] BookId={previousBookId} cleared to 0 after completing final objective; starting automatic exchange for next book.");
                BeginBookExchangeObjective(previousBookId, true, $"{previousBookName}已完成，准备前往摩杜纳兑换下一卷黄道文书。", advanceImmediately: false);
                return;
            }

            FailBookAutomation("当前文书已更换，停止自动执行。");
            return;
        }

        if (!BraveBook.TryGetValue(_bookState.AutomationBookId, out var book))
        {
            FailBookAutomation($"无法继续读取编号为 {_bookState.AutomationBookId} 的文书数据。");
            return;
        }

        _bookState.TotalObjectives = CountBookObjectives(book);
        _bookState.CompletedObjectives = CountCompletedBookObjectives(relicNote, book);

        if (HandleCurrentBookObjective(relicNote, book))
            return;

        if (HandleBookFateGrinding(relicNote, book))
            return;

        if (HandleFateTerritoryDwellWait(relicNote, book))
            return;

        if (!_bookCoordinator.TrySelectNextWork(relicNote, book, out var selection))
        {
            _bookState.CompletedObjectives = CountCompletedBookObjectives(relicNote, book);
            if (_bookState.TotalObjectives > 0 && _bookState.CompletedObjectives >= _bookState.TotalObjectives)
            {
                if (Service.Configuration.AutoExchangeBraveBook)
                {
                    Service.PluginLog.Verbose($"[ZodiacBuddy/BOOK] bookId={_bookState.AutomationBookId} name='{book.Name}' completed ({_bookState.CompletedObjectives}/{_bookState.TotalObjectives}); starting automatic exchange for next book.");
                    BeginBookExchangeObjective(_bookState.AutomationBookId, true, $"{book.Name}已完成，准备前往摩杜纳兑换下一卷黄道文书。", advanceImmediately: false);
                    return;
                }

                FinishBookAutomation(BookAutomationState.Completed, $"{book.Name}已完成。", true);
                return;
            }

            if (_bookCoordinator.HasIncompleteFates(relicNote, book))
            {
                if (_bookCoordinator.IsFateOnlyRemainder(relicNote, book))
                {
                    if (TryBeginBookFateGrinding(relicNote, book))
                        return;

                    _bookCoordinator.BeginFateTerritoryDwellWait();
                    return;
                }

                FailBookAutomation(string.IsNullOrEmpty(_bookState.PlannerBlockReason)
                    ? "未找到可执行的其他目标，无法开始连刷危命任务。"
                    : _bookState.PlannerBlockReason);
                return;
            }

            FailBookAutomation(string.IsNullOrEmpty(_bookState.PlannerBlockReason)
                ? "当前文书尚未完成，但没有可执行的目标。"
                : _bookState.PlannerBlockReason);
            return;
        }

        var kind = selection.Kind;
        var target = selection.Target;
        var fateProbe = selection.FateProbe;
        var leveReroll = selection.LeveReroll;
        _bookState.CurrentObjectiveKind = kind;
        _bookState.CurrentObjective = target;
        _bookState.CurrentFateProbe = fateProbe;
        _bookState.CurrentLeveReroll = leveReroll;
        _bookState.AutomationStatus = $"开始执行{GetCurrentBookObjectiveLabel()}，已完成 {_bookState.CompletedObjectives}/{_bookState.TotalObjectives} 项。";
        Service.PluginLog.Verbose($"[ZodiacBuddy/BOOK] Dispatching {GetCurrentBookObjectiveLabel()} {GetBookObjectiveDebugIdentity(kind, target)} fateProbe={fateProbe} leveReroll={leveReroll} progress={_bookState.CompletedObjectives}/{_bookState.TotalObjectives}.");
        Service.Plugin.PrintStepProgress($"下一项　{GetCurrentBookObjectiveLabel()}");

        if (!DispatchCurrentBookObjective())
            FailBookAutomation(GetCurrentBookObjectiveFailureReason($"无法开始执行{GetCurrentBookObjectiveLabel()}。"));
    }
    private unsafe void HandleBookExchangeObjective()
    {
        if (Svc.Condition[ConditionFlag.BoundByDuty])
            return;

        TickBookExchange();
        _bookState.AutomationStatus = _bookExchangeStatus;

        switch (_bookExchangeState)
        {
            case BookExchangeState.Acquired:
            {
                var acquiredBookId = _bookExchangeAcquiredBookId;
                StopBookExchangeState(false);

                var relicNote = RelicNote.Instance();
                var activeBookId = relicNote != null && relicNote->RelicNoteId != 0 ? relicNote->RelicNoteId : acquiredBookId;
                if (relicNote == null || activeBookId == 0 || !BraveBook.TryGetValue(activeBookId, out var newBook))
                {
                    FailBookAutomation("已兑换新黄道文书，但无法读取新文书数据。");
                    return;
                }

                CancelActiveRun();
                _bookState.AutomationBookId = activeBookId;
                _bookState.AutomationBookName = newBook.Name;
                ClearCurrentBookObjective();
                _bookState.FateTerritoryDwellUntil = DateTime.MinValue;
                _bookState.TotalObjectives = CountBookObjectives(newBook);
                _bookState.CompletedObjectives = CountCompletedBookObjectives(relicNote, newBook);
                _bookCoordinator.Reset(relicNote, newBook);
                _bookState.AutomationStatus = $"已领取{newBook.Name}，开始自动执行（{_bookState.CompletedObjectives}/{_bookState.TotalObjectives}）。";
                LogBookProgressSnapshot(relicNote, newBook, "exchange-acquired");
                LogBookSlotSnapshot(relicNote, newBook);
                Service.Plugin.PrintStepProgress($"已领取{newBook.Name}，开始自动执行。");
                return;
            }
            case BookExchangeState.AllBooksCompleted:
                StopBookExchangeState(false);
                FinishBookAutomation(
                    BookAutomationState.Completed,
                    "当前装备的魂晶武器已完成全部黄道文书，请前往黑衣森林北部林区（林场水车）找加尔赞强化。",
                    true);
                return;
            case BookExchangeState.Failed:
            {
                var reason = string.IsNullOrWhiteSpace(_bookExchangeFailureReason)
                    ? "自动领取或兑换黄道文书失败。"
                    : _bookExchangeFailureReason;
                StopBookExchangeState(false);
                FailBookAutomation(reason);
                return;
            }
            case BookExchangeState.Idle:
                FailBookAutomation("自动领书流程意外中断。");
                return;
        }
    }

    private bool IsCompletedBookClearedByServer()
    {
        if (_bookState.TotalObjectives <= 0)
            return false;

        if (_bookState.CompletedObjectives >= _bookState.TotalObjectives)
            return true;

        if (_bookState.CompletedObjectives < _bookState.TotalObjectives - 1)
            return false;

        return _bookState.CurrentObjectiveKind switch
        {
            BookObjectiveKind.Enemy => IsCompletedEnemyObjectiveReadyForPlannerRelease(),
            BookObjectiveKind.Dungeon => _dungeonAutomationState == DungeonAutomationState.Complete,
            BookObjectiveKind.Fate => _fateAutomation.State == FateAutomationState.Completed,
            BookObjectiveKind.Leve => _leveAutomation.State == LeveAutomationState.Complete,
            _ => false,
        };
    }

    private unsafe bool HandleCurrentBookObjective(RelicNote* relicNote, BraveBook book)
    {
        if (_bookState.CurrentObjectiveKind == BookObjectiveKind.None)
            return false;

        var currentObjective = _bookState.CurrentObjective;
        if (currentObjective is null)
        {
            FailBookAutomation("找不到当前文书目标的数据。");
            return true;
        }

        if (_bookState.CurrentLeveReroll)
        {
            if (currentObjective is not LeveObjectiveDefinition rerollTarget)
            {
                FailBookAutomation("用于刷新理符列表的目标类型有误。");
                return true;
            }

            if (_leveAutomation.State == LeveAutomationState.Complete)
            {
                Service.PluginLog.Verbose($"[ZodiacBuddy/BOOK] Reroll leve completed: leveId={rerollTarget.LeveId} name='{rerollTarget.Name}'.");
                _bookCoordinator.InvalidateLeveOfferGeneration("reroll leve completed");
                _bookCoordinator.RequestFateSweepIfNeeded(relicNote, book, "leve reroll completed");
                ClearCurrentBookObjective();
                return false;
            }

            if (_leveAutomation.State == LeveAutomationState.Unavailable)
            {
                _bookState.UnavailableRerollLeveIds.Add(rerollTarget.LeveId);
                _bookState.LastBlockedLeveIssuer = rerollTarget.Issuer ?? string.Empty;
                Service.PluginLog.Verbose($"[ZodiacBuddy/BOOK] Reroll LeveId={rerollTarget.LeveId} unavailable in offerGeneration={_bookState.LeveOfferGeneration}; trying another known supported leve.");
                ClearCurrentBookObjective();
                return false;
            }

            if (_leveAutomation.State is LeveAutomationState.Failed or LeveAutomationState.Idle)
            {
                FailBookAutomation(GetCurrentBookObjectiveFailureReason($"用于刷新列表的理符任务“{rerollTarget.Name}”已中断。"));
                return true;
            }

            UpdateCurrentBookObjectiveStatus(relicNote);
            return true;
        }

        if (_bookState.CurrentObjectiveKind == BookObjectiveKind.Fate)
        {
            if (currentObjective is not FateObjectiveDefinition fateTarget)
            {
                FailBookAutomation("文书中的危命任务目标类型有误。");
                return true;
            }

            if (_fateAutomation.State == FateAutomationState.Unavailable)
            {
                _bookState.FateProbedSlots.Add(fateTarget.FateSlot);
                Service.PluginLog.Verbose($"[ZodiacBuddy/BOOK] FATE probe unavailable: fateSlot={fateTarget.FateSlot} fateId={fateTarget.FateId} zone='{fateTarget.ZoneName}'.");
                ClearCurrentBookObjective();
                return false;
            }

            if (_fateAutomation.State == FateAutomationState.RetryLater
                && !IsBookObjectiveComplete(relicNote, _bookState.CurrentObjectiveKind, fateTarget))
            {
                _bookState.FateProbedSlots.Add(fateTarget.FateSlot);
                Service.PluginLog.Verbose($"[ZodiacBuddy/BOOK] Required FATE attempt ended without book credit: fateSlot={fateTarget.FateSlot} fateId={fateTarget.FateId} name='{fateTarget.Name}'. Marking it checked for the current sweep and continuing book automation.");
                Service.Plugin.PrintStepProgress($"危命任务“{fateTarget.Name}”失败。先继续执行其他目标，稍后重试。");
                ClearCurrentBookObjective();
                return false;
            }
        }

        if (_bookState.CurrentObjectiveKind == BookObjectiveKind.Leve)
        {
            if (currentObjective is not LeveObjectiveDefinition leveTarget)
            {
                FailBookAutomation("文书中的理符任务目标类型有误。");
                return true;
            }

            if (_leveAutomation.State == LeveAutomationState.Unavailable)
            {
                _bookState.UnavailableLeveIds.Add(leveTarget.LeveId);
                _bookState.LastBlockedLeveIssuer = leveTarget.Issuer ?? string.Empty;
                Service.PluginLog.Verbose($"[ZodiacBuddy/BOOK] Book LeveId={leveTarget.LeveId} unavailable in offerGeneration={_bookState.LeveOfferGeneration}; retaining it as incomplete and trying another leve.");
                ClearCurrentBookObjective();
                return false;
            }
        }

        if (IsBookObjectiveComplete(relicNote, _bookState.CurrentObjectiveKind, currentObjective))
        {
            if (_bookState.CurrentObjectiveKind == BookObjectiveKind.Enemy)
                PrepareCompletedEnemyObjectiveForPlannerRelease();

            if (!CanAdvancePastCurrentBookObjective())
            {
                _bookState.AutomationStatus = $"{GetCurrentBookObjectiveLabel()}已计入文书，等待收尾。";
                return true;
            }

            var completedKind = _bookState.CurrentObjectiveKind;
            var completedTarget = currentObjective;
            var completedLabel = GetCurrentBookObjectiveLabel();
            _bookState.AutomationStatus = $"已完成{completedLabel}，正在选择下一个目标。";
            Service.PluginLog.Verbose($"[ZodiacBuddy/BOOK] Objective completed: {completedLabel}; authoritative book progress={_bookState.CompletedObjectives}/{_bookState.TotalObjectives}.");
            LogBookProgressSnapshot(relicNote, book, "objective-complete");
            _bookCoordinator.HandleCompletedWork(relicNote, book, completedKind, completedTarget);
            ClearCurrentBookObjective();
            return false;
        }

        if (HasCurrentBookObjectiveFailed())
        {
            FailBookAutomation(GetCurrentBookObjectiveFailureReason($"{GetCurrentBookObjectiveLabel()}已中断，尚未计入文书。"));
            return true;
        }

        UpdateCurrentBookObjectiveStatus(relicNote);
        return true;
    }

    private string GetCurrentBookObjectiveFailureReason(string fallback)
    {
        if (_bookState.CurrentObjectiveKind == BookObjectiveKind.Leve
            && _leveAutomation.State == LeveAutomationState.Failed
            && !string.IsNullOrWhiteSpace(_leveAutomation.Status))
            return _leveAutomation.Status;

        return fallback;
    }

    private unsafe bool HandleFateTerritoryDwellWait(RelicNote* relicNote, BraveBook book)
    {
        if (_bookState.FateTerritoryDwellUntil == DateTime.MinValue)
            return false;

        if (!_bookCoordinator.HasIncompleteFates(relicNote, book))
        {
            _bookState.FateTerritoryDwellUntil = DateTime.MinValue;
            return false;
        }

        if (_bookCoordinator.TryGetActionableIncompleteFateInCurrentTerritory(relicNote, book, IsBookFateActionableInCurrentTerritory, out var localFate))
        {
            Service.PluginLog.Verbose($"[ZodiacBuddy/BOOK] Required FATE became actionable while idling: fateId={localFate.FateId} name='{localFate.Name}'.");
            _bookCoordinator.RequestFateSweep(relicNote, book, "required FATE became actionable in the current territory");
            return false;
        }

        if (DateTime.Now < _bookState.FateTerritoryDwellUntil)
        {
            var seconds = Math.Max(1, (int)Math.Ceiling((_bookState.FateTerritoryDwellUntil - DateTime.Now).TotalSeconds));
            _bookState.AutomationStatus = $"等待剩余危命任务出现，{seconds} 秒后再次检查各区域。";
            return true;
        }

        _bookCoordinator.RequestFateSweep(relicNote, book, "idle FATE wait elapsed");
        return false;
    }

    private unsafe void UpdateCurrentBookObjectiveStatus(RelicNote* relicNote)
    {
        _bookState.AutomationStatus = (_bookState.CurrentObjectiveKind, _bookState.CurrentObjective) switch
        {
            (BookObjectiveKind.Enemy, EnemyObjectiveDefinition enemy)
                => $"正在执行{GetCurrentBookObjectiveLabel()}（{relicNote->GetMonsterProgress(enemy.MonsterSlot)}/3）",
            (BookObjectiveKind.Dungeon, DungeonObjectiveDefinition) => _dungeonAutomationStatus,
            (BookObjectiveKind.Fate, FateObjectiveDefinition) => _fateAutomation.Status,
            (BookObjectiveKind.Leve, LeveObjectiveDefinition) => _leveAutomation.Status,
            _ => _bookState.AutomationStatus,
        };
    }
}
