using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Text;
using Dalamud.Memory;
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
    private const int LeveAcceptSyncGraceMs = 2500;
    private const int LeveFailureCloseTimeoutMs = 2500;

    private enum LeveAllowanceCheckStatus { Allowed, DataUnavailable, Exhausted }

    private static unsafe LeveAllowanceCheckStatus CheckLeveAllowanceForAcquisition(
        LeveObjectiveDefinition target, bool rerollMode, out string message)
    {
        var questManager = QuestManager.Instance();
        if (questManager == null)
        {
            message = "暂时无法读取理符受理限额，请等待角色数据加载完成后重试。";
            return LeveAllowanceCheckStatus.DataUnavailable;
        }

        message = string.Empty;
        if (IsLeveAccepted(target.LeveId, out _))
            return LeveAllowanceCheckStatus.Allowed;

        if (questManager->NumLeveAllowances == 0)
        {
            message = rerollMode
                ? $"理符受理限额不足（当前剩余 0），无法接取用于刷新列表的理符任务“{target.Name}”，已停止自动执行。"
                : $"理符受理限额不足（当前剩余 0），无法接取“{target.Name}”，已停止自动执行。";
            return LeveAllowanceCheckStatus.Exhausted;
        }
        return LeveAllowanceCheckStatus.Allowed;
    }

    private void OnLeveChatMessage(IHandleableChatMessage message)
    {
        var runId = _leveContext.AutomationRunId;
        if (runId == 0 || !_automationRun.IsActive(runId) || _leveContext.AutomationState != LeveAutomationState.Acquiring
            || !string.IsNullOrEmpty(_leveContext.PendingFailureMessage) || message.LogKind != XivChatType.ErrorMessage)
            return;

        // CN LogMessage 1432
        var text = message.OriginalMessage.ToString().Trim();
        if (!text.Contains("理符受理限额不足", StringComparison.Ordinal))
            return;

        _leveContext.AllowanceExhaustedRunId = runId;
        _leveContext.AllowanceExhaustedChatText = text;
        _leveContext.AllowanceExhaustedNotified = true;
    }

    private void BeginLeveFailureClose(string reason)
    {
        _leveContext.PendingFailureMessage = reason;
        _leveContext.FailureCloseStartedAt = DateTime.Now;
        _leveContext.AutomationStatus = reason;
    }

    private unsafe void DriveLeveFailureClose()
    {
        var issuerInteraction = Svc.Condition[ConditionFlag.OccupiedInQuestEvent]
            || (GenericHelpers.TryGetAddonByName<AtkUnitBase>("GuildLeve", out var guild) && guild != null && guild->IsVisible)
            || (GenericHelpers.TryGetAddonByName<AtkUnitBase>("JournalDetail", out var journal) && journal != null && journal->IsVisible);
        if (issuerInteraction)
        {
            var promptOpen = GenericHelpers.TryGetAddonByName<AtkUnitBase>("SelectYesno", out var prompt)
                && prompt != null && prompt->IsVisible;
            if (promptOpen && GenericHelpers.IsAddonReady(prompt) && EzThrottler.Throttle("ZBR_LeveFailureNo", 700))
                new AddonMaster.SelectYesno(prompt).No();

            if ((promptOpen || TryExitLeveIssuerUi("after allowance failure"))
                && (DateTime.Now - _leveContext.FailureCloseStartedAt).TotalMilliseconds < LeveFailureCloseTimeoutMs)
                return;
        }

        var reason = _leveContext.PendingFailureMessage;
        var drivenByBookPlanner = _leveContext.DrivenByBookPlanner;
        FailLeveAutomation(reason);
        if (!drivenByBookPlanner)
            ZodiacBuddyPlugin.PrintError(reason);
    }

    private unsafe void DriveLeveAcquisition()
    {
        if (!string.IsNullOrEmpty(_leveContext.PendingFailureMessage))
        {
            DriveLeveFailureClose();
            return;
        }

        if (IsLeveAccepted(_leveContext.AutomationTarget.LeveId, out _))
        {
            if (_leveContext.AcquireCompletedAt == DateTime.MinValue)
            {
                _leveContext.AcquireCompletedAt = DateTime.Now;
                Service.PluginLog.Verbose($"[ZodiacBuddy/LEVE] Exact LeveId={_leveContext.AutomationTarget.LeveId} is accepted; unwinding the issuer menu before departure.");
            }

            if (TryExitLeveIssuerUi("after acceptance"))
                return;
            if ((DateTime.Now - _leveContext.AcquireCompletedAt).TotalMilliseconds < LeveIssuerExitSettleMs)
                return;

            _leveContext.AutomationState = LeveAutomationState.TravelingToStart;
            _leveContext.AutomationStatus = "已接取指定理符并关闭菜单，正在查找起始标记。";
            _leveContext.NoObjectiveSince = DateTime.Now.AddMilliseconds(500);
            Service.PluginLog.Verbose($"[ZodiacBuddy/LEVE] Issuer UI closed after accepting LeveId={_leveContext.AutomationTarget.LeveId}; moving to its start marker.");
            return;
        }

        if (_leveContext.AllowanceExhaustedNotified && _leveContext.AllowanceExhaustedRunId == _leveContext.AutomationRunId)
        {
            BeginLeveFailureClose($"{_leveContext.AllowanceExhaustedChatText} 无法接取“{_leveContext.AutomationTarget.Name}”，已停止自动执行。");
            return;
        }

        // Both the allowance count and the accepted quest list can lag behind the request.
        if (_leveContext.AcceptRequestedAt != DateTime.MinValue)
        {
            if ((DateTime.Now - _leveContext.AcceptRequestedAt).TotalMilliseconds < LeveAcceptSyncGraceMs)
            {
                _leveContext.AutomationStatus = "正在等待服务器同步理符接取结果。";
                if (!_leveContext.AcceptConfirmClicked)
                    TryConfirmLeveAcquisition();
                return;
            }

            _leveContext.AcceptRequestedAt = DateTime.MinValue;
            _leveContext.AcceptConfirmClicked = false;
        }

        var allowance = CheckLeveAllowanceForAcquisition(_leveContext.AutomationTarget, _leveContext.RerollMode, out var allowanceMessage);
        if (allowance == LeveAllowanceCheckStatus.DataUnavailable)
        {
            _leveContext.AutomationStatus = allowanceMessage;
            return;
        }
        if (allowance == LeveAllowanceCheckStatus.Exhausted)
        {
            BeginLeveFailureClose(allowanceMessage);
            return;
        }

        if (TryDriveLeveTalk())
            return;

        if (TryConfirmLeveAcquisition())
            return;

        if (GenericHelpers.TryGetAddonByName<AtkUnitBase>("GuildLeve", out var guildLeve) && guildLeve != null && GenericHelpers.IsAddonReady(guildLeve))
        {
            DriveGuildLeveSelection(guildLeve);
            return;
        }

        if (GenericHelpers.TryGetAddonByName<AtkUnitBase>("SelectString", out var selectString) && selectString != null && GenericHelpers.IsAddonReady(selectString))
        {
            DriveLeveIssuerMenu(new AddonMaster.SelectString(selectString));
            return;
        }

        var issuer = FindLeveIssuer(_leveContext.AutomationTarget);
        if (issuer == null)
        {
            _leveContext.AutomationStatus = $"等待{GetLeveIssuerName(_leveContext.AutomationTarget.Issuer)}出现。";
            return;
        }

        var player = Player.Object;
        if (player == null)
            return;

        var distance = Vector3.Distance(player.Position, issuer.Position);
        if (distance > LeveInteractDistance)
        {
            _leveContext.AutomationStatus = $"距离理符发行人 {distance:F1} 米，正在靠近。";
            EnsureLeveFieldNavigation(issuer.Position, NavigationPurpose.LeveMapFlagTravel, "理符发行人");
            return;
        }

        if (Svc.Condition[ConditionFlag.Mounted])
        {
            EnqueueDismount();
            return;
        }

        if (EzThrottler.Throttle("ZBR_LeveIssuerInteract", 1200))
        {
            TargetSystem.Instance()->Target = (GameObject*)issuer.Address;
            TargetSystem.Instance()->InteractWithObject((GameObject*)issuer.Address, false);
            Service.PluginLog.Verbose($"[ZodiacBuddy/LEVE] Interacted with issuer '{issuer.Name.TextValue}' for LeveId={_leveContext.AutomationTarget.LeveId}.");
        }
    }

    private unsafe bool TryConfirmLeveAcquisition()
    {
        if (!GenericHelpers.TryGetAddonByName<AtkUnitBase>("SelectYesno", out var yesNo) || yesNo == null || !GenericHelpers.IsAddonReady(yesNo))
            return false;

        if (EzThrottler.Throttle("ZBR_LeveAcquireYesNo", 700))
        {
            var master = new AddonMaster.SelectYesno(yesNo);
            Service.PluginLog.Verbose($"[ZodiacBuddy/LEVE] Acquisition SelectYesno prompt='{master.Text}'. Choosing Yes.");
            _leveContext.AcceptConfirmClicked = true;
            _leveContext.AcceptRequestedAt = DateTime.Now;
            master.Yes();
        }
        return true;
    }

    private unsafe void DriveGuildLeveSelection(AtkUnitBase* guildLeve)
    {
        var targetName = _leveContext.AutomationTarget.Name.Trim();
        var selectedName = ReadAtkString(guildLeve->AtkValues[1233]);

        if (selectedName.Equals(targetName, StringComparison.OrdinalIgnoreCase)
            && GenericHelpers.TryGetAddonByName<AtkUnitBase>("JournalDetail", out var journalDetail)
            && journalDetail != null
            && GenericHelpers.IsAddonReady(journalDetail))
        {
            var journal = new AddonMaster.JournalDetail(journalDetail);
            if (EzThrottler.Throttle("ZBR_LeveAcceptExact", 800))
            {
                var allowance = CheckLeveAllowanceForAcquisition(_leveContext.AutomationTarget, _leveContext.RerollMode, out var allowanceMessage);
                if (allowance == LeveAllowanceCheckStatus.Exhausted)
                {
                    BeginLeveFailureClose(allowanceMessage);
                    return;
                }
                if (allowance == LeveAllowanceCheckStatus.DataUnavailable)
                {
                    _leveContext.AutomationStatus = allowanceMessage;
                    return;
                }

                Service.PluginLog.Verbose($"[ZodiacBuddy/LEVE] Accepting exact LeveId={_leveContext.AutomationTarget.LeveId} from JournalDetail.");
                _leveContext.AcceptRequestedAt = DateTime.Now;
                _leveContext.AcceptConfirmClicked = false;
                journal.AcceptMap();
            }
            return;
        }

        var count = guildLeve->AtkValues[25].UInt;
        for (var i = 0; i < count; i++)
        {
            var value = guildLeve->AtkValues[626 + i * 2];
            if (!IsLeveGuildStringValue(value.Type))
                break;

            var name = ReadAtkString(value);
            if (!name.Equals(targetName, StringComparison.OrdinalIgnoreCase))
                continue;

            if (EzThrottler.Throttle("ZBR_LeveSelectExact", 700))
            {
                Callback.Fire(guildLeve, true, 13, i, (int)_leveContext.AutomationTarget.LeveId);
                Service.PluginLog.Verbose($"[ZodiacBuddy/LEVE] Selected exact GuildLeve offering index={i}, LeveId={_leveContext.AutomationTarget.LeveId}, name='{name}'.");
            }
            return;
        }

        var unavailableMessage = $"{GetLeveIssuerName(_leveContext.AutomationTarget)}当前未提供理符任务“{_leveContext.AutomationTarget.Name}”（编号 {_leveContext.AutomationTarget.LeveId}）。";
        if (_leveContext.AllowUnavailableReturn)
            BeginLeveUnavailableClose(unavailableMessage);
        else
            FailLeveAutomation(unavailableMessage);
    }
    private static unsafe string ReadAtkString(AtkValue value)
        => IsLeveGuildStringValue(value.Type) && value.String.Value != null
            ? MemoryHelper.ReadSeStringNullTerminated((nint)value.String.Value).GetText().Trim()
            : string.Empty;
    private static bool IsLeveGuildStringValue(AtkValueType type)
        => type is AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString;
    private static unsafe bool TryDriveLeveTalk()
    {
        if (!GenericHelpers.TryGetAddonByName<AtkUnitBase>("Talk", out var talk) || talk == null || !GenericHelpers.IsAddonReady(talk))
            return false;

        if (EzThrottler.Throttle("ZBR_LeveTalk", 350))
            new AddonMaster.Talk(talk).Click();
        return true;
    }
    private unsafe IGameObject? FindLeveIssuer(LeveObjectiveDefinition target)
    {
        var issuerName = GetLeveIssuerName(target);
        var issuerBaseId = target.IssuerBaseId;
        var player = Player.Object;
        IGameObject? best = null;
        var bestDistance = float.MaxValue;
        foreach (var obj in Svc.Objects)
        {
            if (obj.Address == nint.Zero || !obj.IsTargetable)
                continue;

            var matches = (issuerBaseId != 0 && obj.BaseId == issuerBaseId)
                || (!string.IsNullOrEmpty(issuerName) && obj.Name.TextValue.Equals(issuerName, StringComparison.OrdinalIgnoreCase));
            if (!matches)
                continue;

            var distance = player == null ? 0f : Vector3.Distance(player.Position, obj.Position);
            if (distance >= bestDistance)
                continue;
            best = obj;
            bestDistance = distance;
        }
        return best;
    }
    private void DriveLeveIssuerMenu(AddonMaster.SelectString master)
    {
        if (master.Entries.Length == 0 || !EzThrottler.Throttle("ZBR_LeveIssuerMenu", 700))
            return;

        var gcId = BraveLeveCatalog.ResolveGrandCompanyId(_leveContext.AutomationTarget);
        if (gcId != 0)
        {
            var company = BraveLeveCatalog.GetGrandCompanyName(gcId);
            foreach (var entry in master.Entries)
            {
                if (!BraveLeveCatalog.IsExactGrandCompanyMenuEntry(entry.Text, gcId))
                    continue;
                Service.PluginLog.Verbose($"[ZodiacBuddy/LEVE] Selecting exact Grand Company issuer menu index {entry.Index} '{entry.Text}' for {company} LeveId={_leveContext.AutomationTarget.LeveId}.");
                entry.Select();
                return;
            }

            foreach (var entry in master.Entries)
            {
                if (!BraveLeveCatalog.IsGrandCompanyMenuEntry(entry.Text, gcId))
                    continue;
                Service.PluginLog.Verbose($"[ZodiacBuddy/LEVE] Selecting Grand Company issuer menu index {entry.Index} '{entry.Text}' for {company} LeveId={_leveContext.AutomationTarget.LeveId}.");
                entry.Select();
                return;
            }

            foreach (var entry in master.Entries)
            {
                if (!BraveLeveCatalog.IsGrandCompanyBridgeMenuEntry(entry.Text))
                    continue;
                Service.PluginLog.Verbose($"[ZodiacBuddy/LEVE] Selecting Grand Company bridge menu index {entry.Index} '{entry.Text}' while looking for {company} LeveId={_leveContext.AutomationTarget.LeveId}.");
                entry.Select();
                return;
            }

            if (EzThrottler.Throttle("ZBR_LeveGcMenuMissing", 3000))
            {
                var entries = string.Join(" | ", master.Entries.Select(entry => $"{entry.Index}:'{entry.Text}'"));
                Service.PluginLog.Warning($"[ZodiacBuddy/LEVE] Could not find '{company}' or a Grand Company bridge in SelectString for LeveId={_leveContext.AutomationTarget.LeveId}. Entries: {entries}");
            }
            return;
        }

        foreach (var entry in master.Entries)
        {
            if (!BraveLeveCatalog.IsExactBattlecraftMenuEntry(entry.Text))
                continue;
            Service.PluginLog.Verbose($"[ZodiacBuddy/LEVE] Selecting exact issuer menu index {entry.Index} '{entry.Text}' for battlecraft leves.");
            entry.Select();
            return;
        }

        foreach (var entry in master.Entries)
        {
            if (!BraveLeveCatalog.IsBattlecraftMenuEntry(entry.Text))
                continue;
            Service.PluginLog.Verbose($"[ZodiacBuddy/LEVE] Selecting issuer menu index {entry.Index} '{entry.Text}' for battlecraft leves.");
            entry.Select();
            return;
        }

        var fallback = master.Entries[0];
        Service.PluginLog.Verbose($"[ZodiacBuddy/LEVE] Battlecraft label was not found; selecting issuer menu fallback index {fallback.Index} '{fallback.Text}'.");
        fallback.Select();
    }
    private static string GetLeveIssuerName(LeveObjectiveDefinition target)
        => BraveLeveCatalog.ResolveIssuerName(target);
    private static string GetLeveIssuerName(string issuer)
    {
        var suffix = issuer.IndexOf(" (", StringComparison.Ordinal);
        return suffix < 0 ? issuer : issuer[..suffix];
    }
    private static unsafe bool IsLeveAccepted(uint leveId, out FFXIVClientStructs.FFXIV.Application.Network.WorkDefinitions.LeveWork work)
    {
        work = default;
        var questManager = QuestManager.Instance();
        if (questManager == null)
            return false;

        foreach (var candidate in questManager->LeveQuests.ToArray())
        {
            if (candidate.LeveId != leveId)
                continue;
            work = candidate;
            return true;
        }
        return false;
    }
    private unsafe bool TryExitLeveIssuerUi(string reason)
    {
        if (TryDriveLeveTalk())
            return true;

        if (GenericHelpers.TryGetAddonByName<AtkUnitBase>("JournalDetail", out var journalDetail) && journalDetail != null && GenericHelpers.IsAddonReady(journalDetail))
        {
            journalDetail->Close(true);
            return true;
        }

        if (GenericHelpers.TryGetAddonByName<AtkUnitBase>("GuildLeve", out var guildLeve) && guildLeve != null && GenericHelpers.IsAddonReady(guildLeve))
        {
            guildLeve->Close(true);
            return true;
        }

        if (!GenericHelpers.TryGetAddonByName<AtkUnitBase>("SelectString", out var selectString) || selectString == null || !GenericHelpers.IsAddonReady(selectString))
            return false;

        var master = new AddonMaster.SelectString(selectString);
        if (master.Entries.Length == 0)
            return true;
        if (!EzThrottler.Throttle("ZBR_LeveExitIssuerMenu", 700))
            return true;

        var exit = master.Entries[^1];
        Service.PluginLog.Verbose($"[ZodiacBuddy/LEVE] Leaving issuer menu {reason} via index {exit.Index} '{exit.Text}'.");
        exit.Select();
        return true;
    }
    private void BeginLeveUnavailableClose(string message)
    {
        _leveContext.AutomationState = LeveAutomationState.UnavailableClosing;
        _leveContext.AutomationStatus = message;
        _leveContext.AcquireCompletedAt = DateTime.Now;
        Service.PluginLog.Verbose($"[ZodiacBuddy/LEVE] {message} Returning control to the book planner after closing issuer UI.");
    }
    private void DriveLeveUnavailableClose()
    {
        if (TryExitLeveIssuerUi("after unavailable offering"))
            return;
        if ((DateTime.Now - _leveContext.AcquireCompletedAt).TotalMilliseconds < LeveIssuerExitSettleMs)
            return;

        StopLeveRotationSolver("leve offering was unavailable");
        _automationRun.ReplaceNavigation();
        ClearLeveNavigationResult();
        Svc.Framework.Update -= ObserveLeveAutomation;
        _automationRun.Cancel();
        _leveContext.AutomationRunId = 0;
        _leveContext.AutomationState = LeveAutomationState.Unavailable;
        Service.PluginLog.Verbose($"[ZodiacBuddy/LEVE] LeveId={_leveContext.AutomationTarget.LeveId} returned as temporarily unavailable to the book planner.");
    }
}
