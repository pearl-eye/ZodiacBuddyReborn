using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons;
using ECommons.DalamudServices;
using ECommons.GameHelpers;
using ECommons.Throttlers;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ZodiacBuddy.Stages.Animus.Data;

namespace ZodiacBuddy.Stages.Animus;

internal enum BookExchangeState
{
    Idle,
    Preparing,
    Teleporting,
    MovingToNpc,
    Landing,
    Interacting,
    ClosingUi,
    Acquired,
    AllBooksCompleted,
    Failed,
}

internal partial class AnimusManager
{
    private const float BookExchangeInteractDistance = 3.5f;
    private const int BookExchangeMoveTimeoutSeconds = 90;
    private const int BookExchangeNpcLoadTimeoutSeconds = 20;
    private const int BookExchangeNavmeshReadyTimeoutSeconds = 30;
    private const int BookExchangeLandingRecoveryTimeoutSeconds = 15;
    private const int BookExchangeClosingUiTimeoutSeconds = 20;
    private const string BookExchangeUnrecognizedMenu = "无法可靠识别古·茱萨娜文书菜单，为防止打乱换书顺序已停止";
    private const float BookExchangeLocalWalkThreshold = 110f;
    private const float BookExchangeMountFlightDistance = 30f;
    private const int BookExchangeMountTimeoutSeconds = 10;
    private const int BookExchangeDismountRecoveryMs = 3000;
    private const int BookExchangeLandingRecoveryMaxAttempts = 4;
    private const float BookExchangeLandingRecoveryRadius = 10f;
    private const float BookExchangeApproachDistance = 2.25f;
    private const float BookExchangeApproachFallbackDistance = 3.25f;
    private const float BookExchangeLocalLayerVerticalTolerance = 8f;
    private const int BookExchangeTeleportRetrySeconds = 5;
    private const int BookExchangeTeleportPostCastGraceSeconds = 5;
    private const int BookExchangeTeleportMaxAttempts = 3;
    private const int BookExchangeTeleportTimeoutSeconds = 75;
    private const int BookExchangeInteractTimeoutSeconds = 45;
    private const int BookExchangePostUiInteractCooldownMs = 800;
    private const int BookExchangePostYesNoInteractCooldownMs = 2500;
    private const int BookExchangeUiSettleMs = 500;

    private enum BookExchangePendingOutcome
    {
        None,
        AllBooksCompleted,
        Failed,
    }

    private enum BookExchangePaladinBranch
    {
        None,
        Sword,
        Shield,
    }

    private BookExchangeState _bookExchangeState = BookExchangeState.Idle;
    private string _bookExchangeStatus = "空闲";
    private string _bookExchangeFailureReason = string.Empty;
    private uint _bookExchangePreviousBookId;
    private bool _bookExchangePreviousBookWasComplete;
    private uint _bookExchangeAcquiredBookId;

    private int _bookExchangeTeleportAttempts;
    private DateTime _bookExchangeTeleportNextRetryAt = DateTime.MinValue;
    private DateTime _bookExchangeTeleportDeadline = DateTime.MinValue;
    private bool _bookExchangeTeleportCastObserved;
    private DateTime _bookExchangeTeleportCastEndedAt = DateTime.MinValue;
    private bool _bookExchangeEnteredBetweenAreas;
    private bool _bookExchangeCombatCleanupActive;

    private DateTime _bookExchangeMoveStartedAt;
    private DateTime _bookExchangeNpcLoadStartedAt;
    private DateTime _bookExchangeNavmeshReadyStartedAt;
    private DateTime _bookExchangeLandingRecoveryStartedAt;
    private DateTime _bookExchangeClosingUiStartedAt;
    private bool _bookExchangePendingBranchSwitch;
    private bool _bookExchangeHasMainHandAtma;
    private bool _bookExchangeHasOffHandAtma;
    private bool _bookExchangeNavPending;
    private DateTime _bookExchangeMountRequestedAt = DateTime.MinValue;
    private bool _bookExchangeMountFallbackToWalk;
    private DateTime _bookExchangeDismountRequestedAt = DateTime.MinValue;
    private int _bookExchangeLandingRecoveryAttempts;
    private bool _bookExchangeLandingRecoveryPending;
    private DateTime _bookExchangeInteractStartedAt = DateTime.MinValue;
    private DateTime _bookExchangeLastUiActivityAt = DateTime.MinValue;
    private DateTime _bookExchangeLastYesNoConfirmedAt = DateTime.MinValue;
    private DateTime _bookExchangeUiClosedAt = DateTime.MinValue;

    private bool _bookExchangePaladinSwordComplete;
    private bool _bookExchangePaladinShieldComplete;
    private BookExchangePaladinBranch _bookExchangeCurrentPldBranch = BookExchangePaladinBranch.None;
    private bool _bookExchangePaladinSwordScanned;
    private uint _bookExchangePaladinSwordBestBookId;
    private bool _bookExchangePaladinShieldScanned;
    private uint _bookExchangePaladinShieldBestBookId;
    private uint _bookExchangeExpectedBookId;
    private BookExchangeCategory _bookExchangeLastSelectedCategory;
    private readonly HashSet<(BookExchangePaladinBranch Branch, BookExchangeCategory Category)> _bookExchangeCompletedCategories = [];
    private BookExchangePendingOutcome _bookExchangePendingOutcome = BookExchangePendingOutcome.None;
    private string _bookExchangePendingFailureMessage = string.Empty;

    private bool StartBookExchange(uint previousBookId, bool previousBookWasComplete)
    {
        ResetRunStateForNewCycle();
        ResetBookExchangeFields();

        if (!BookExchangeCatalog.HasEquippedAtmaWeapon(out var hasMainHandAtma, out var hasOffHandAtma))
        {
            FailBookExchange("请先装备“上古武器·魂晶”，再使用自动领书或换书功能。");
            return false;
        }

        var poetics = BookExchangeCatalog.GetPoeticsCount();

        if (Svc.ClientState.TerritoryType != BookExchangeCatalog.MorDhonaTerritoryId
            && Service.Configuration.DisableTeleport)
        {
            FailBookExchange("已在设置中禁用传送，无法自动前往摩杜纳领取黄道文书。");
            return false;
        }

        _bookExchangePreviousBookId = previousBookId;
        _bookExchangePreviousBookWasComplete = previousBookWasComplete;
        _bookExchangeHasMainHandAtma = hasMainHandAtma;
        _bookExchangeHasOffHandAtma = hasOffHandAtma;
        _bookExchangePaladinSwordComplete = !hasMainHandAtma;
        _bookExchangePaladinShieldComplete = !hasOffHandAtma;

        StartAutomationRun();
        _bookExchangeState = BookExchangeState.Preparing;
        _bookExchangeStatus = $"准备前往{BookExchangeCatalog.MorDhonaName}找{BookExchangeCatalog.GjusanaName}兑换黄道文书。";
        Service.PluginLog.Verbose(
            $"[ZodiacBuddy/BOOK-EXCHANGE] Started book exchange previousBookId={previousBookId} previousComplete={previousBookWasComplete} mainAtma={hasMainHandAtma} offAtma={hasOffHandAtma} poetics={poetics}.");
        return true;
    }

    private void StopBookExchangeState(bool cancelled)
    {
        StopBookExchangeCombatCleanup();
        _bookExchangeNavPending = false;
        if (cancelled && _bookExchangeState is not (BookExchangeState.Idle or BookExchangeState.Acquired or BookExchangeState.AllBooksCompleted or BookExchangeState.Failed))
            _bookExchangeStatus = "已取消自动领书。";

        ResetBookExchangeFields();
    }

    private void ResetBookExchangeFields()
    {
        _bookExchangeState = BookExchangeState.Idle;
        _bookExchangeFailureReason = string.Empty;
        _bookExchangePreviousBookId = 0;
        _bookExchangePreviousBookWasComplete = false;
        _bookExchangeAcquiredBookId = 0;
        _bookExchangeTeleportAttempts = 0;
        _bookExchangeTeleportNextRetryAt = DateTime.MinValue;
        _bookExchangeTeleportDeadline = DateTime.MinValue;
        _bookExchangeTeleportCastObserved = false;
        _bookExchangeTeleportCastEndedAt = DateTime.MinValue;
        _bookExchangeEnteredBetweenAreas = false;
        _bookExchangeCombatCleanupActive = false;
        _bookExchangeNavPending = false;
        _bookExchangeMoveStartedAt = DateTime.MinValue;
        _bookExchangeNpcLoadStartedAt = DateTime.MinValue;
        _bookExchangeNavmeshReadyStartedAt = DateTime.MinValue;
        _bookExchangeClosingUiStartedAt = DateTime.MinValue;
        _bookExchangeHasMainHandAtma = false;
        _bookExchangeHasOffHandAtma = false;
        _bookExchangeMountRequestedAt = DateTime.MinValue;
        _bookExchangeMountFallbackToWalk = false;
        ResetBookExchangeLanding();
        _bookExchangeInteractStartedAt = DateTime.MinValue;
        _bookExchangeLastUiActivityAt = DateTime.MinValue;
        _bookExchangeLastYesNoConfirmedAt = DateTime.MinValue;
        _bookExchangeUiClosedAt = DateTime.MinValue;
        ResetBookExchangeSelection();
        _bookExchangePendingOutcome = BookExchangePendingOutcome.None;
        _bookExchangePendingFailureMessage = string.Empty;
    }

    private void ResetBookExchangeSelection()
    {
        _bookExchangePendingBranchSwitch = false;
        _bookExchangePaladinSwordScanned = false;
        _bookExchangePaladinSwordBestBookId = 0;
        _bookExchangePaladinShieldScanned = false;
        _bookExchangePaladinShieldBestBookId = 0;
        _bookExchangeExpectedBookId = 0;
        _bookExchangeLastSelectedCategory = BookExchangeCategory.Unknown;
        _bookExchangeCompletedCategories.Clear();
        _bookExchangePaladinSwordComplete = !_bookExchangeHasMainHandAtma;
        _bookExchangePaladinShieldComplete = !_bookExchangeHasOffHandAtma;
        _bookExchangeCurrentPldBranch = BookExchangePaladinBranch.None;
    }

    private unsafe void TickBookExchange()
    {
        switch (_bookExchangeState)
        {
            case BookExchangeState.Preparing:
                TickBookExchangePreparing();
                break;
            case BookExchangeState.Teleporting:
                TickBookExchangeTeleporting();
                break;
            case BookExchangeState.MovingToNpc:
                TickBookExchangeMovingToNpc();
                break;
            case BookExchangeState.Landing:
                TickBookExchangeLanding();
                break;
            case BookExchangeState.Interacting:
                TickBookExchangeInteracting();
                break;
            case BookExchangeState.ClosingUi:
                TickBookExchangeClosingUi();
                break;
        }
    }

    private unsafe void TickBookExchangePreparing()
    {
        if (Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51])
            return;

        if (Svc.Condition[ConditionFlag.InCombat])
        {
            _bookExchangeStatus = "处于战斗中，先清理仇恨后再前往摩杜纳。";
            TickBookExchangeCombatCleanup();
            return;
        }

        StopBookExchangeCombatCleanup();

        if (IsNearGjusanaArea()
            || (Svc.ClientState.TerritoryType == BookExchangeCatalog.MorDhonaTerritoryId && Service.Configuration.DisableTeleport))
        {
            BeginBookExchangeMove();
            _bookExchangeStatus = $"已在{BookExchangeCatalog.MorDhonaName}，正在前往{BookExchangeCatalog.GjusanaName}处。";
            return;
        }

        if (Svc.Condition[ConditionFlag.Mounted])
        {
            _bookExchangeStatus = "正在下坐骑，准备传送至摩杜纳。";
            if (CanAct && EzThrottler.Throttle("ZBR_BookExchangePreTeleportDismount", 1000))
                ActionManager.Instance()->UseAction(ActionType.Mount, 0);
            return;
        }

        if (!CanAct || !GenericHelpers.IsScreenReady())
            return;

        _bookExchangeTeleportAttempts = 1;
        _bookExchangeTeleportNextRetryAt = DateTime.Now.AddSeconds(BookExchangeTeleportRetrySeconds);
        _bookExchangeTeleportDeadline = DateTime.Now.AddSeconds(BookExchangeTeleportTimeoutSeconds);
        _bookExchangeTeleportCastObserved = false;
        _bookExchangeTeleportCastEndedAt = DateTime.MinValue;
        _bookExchangeEnteredBetweenAreas = false;
        Teleport(BookExchangeCatalog.RevenantsTollAetheryteId);
        _bookExchangeState = BookExchangeState.Teleporting;
        _bookExchangeStatus = $"正在传送至{BookExchangeCatalog.MorDhonaName}（丧灵钟），找{BookExchangeCatalog.GjusanaName}兑换黄道文书。";
        Service.Plugin.PrintStepProgress($"正在前往{BookExchangeCatalog.MorDhonaName}找{BookExchangeCatalog.GjusanaName}兑换黄道文书。");
        Service.PluginLog.Verbose($"[ZodiacBuddy/BOOK-EXCHANGE] Teleporting to Mor Dhona (aetheryte {BookExchangeCatalog.RevenantsTollAetheryteId}) attempt=1/{BookExchangeTeleportMaxAttempts}.");
    }

    private void TickBookExchangeTeleporting()
    {
        if ((IsNearGjusanaArea() || (_bookExchangeEnteredBetweenAreas && Svc.ClientState.TerritoryType == BookExchangeCatalog.MorDhonaTerritoryId))
            && !Svc.Condition[ConditionFlag.BetweenAreas]
            && !Svc.Condition[ConditionFlag.BetweenAreas51]
            && GenericHelpers.IsScreenReady())
        {
            StopBookExchangeCombatCleanup();
            BeginBookExchangeMove();
            _bookExchangeStatus = $"已抵达{BookExchangeCatalog.MorDhonaName}，正在前往{BookExchangeCatalog.GjusanaName}处。";
            Service.PluginLog.Verbose("[ZodiacBuddy/BOOK-EXCHANGE] Arrived in Mor Dhona; moving to G'jusana.");
            return;
        }

        if (DateTime.Now >= _bookExchangeTeleportDeadline)
        {
            FailBookExchange($"传送至{BookExchangeCatalog.MorDhonaName}超时，未能抵达{BookExchangeCatalog.GjusanaName}处。");
            return;
        }

        if (_bookExchangeEnteredBetweenAreas && !Svc.Condition[ConditionFlag.BetweenAreas]
            && !Svc.Condition[ConditionFlag.BetweenAreas51] && GenericHelpers.IsScreenReady()
            && Svc.ClientState.TerritoryType != BookExchangeCatalog.MorDhonaTerritoryId)
            _bookExchangeEnteredBetweenAreas = false;

        if (!_bookExchangeEnteredBetweenAreas)
        {
            if (Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51])
            {
                _bookExchangeEnteredBetweenAreas = true;
                return;
            }

            if (Svc.Condition[ConditionFlag.InCombat])
            {
                _bookExchangeStatus = "传送被敌人打断，正在清理仇恨。";
                TickBookExchangeCombatCleanup();
                return;
            }

            StopBookExchangeCombatCleanup();

            var teleportCasting = Svc.Condition[ConditionFlag.Casting] || Svc.Condition[ConditionFlag.Casting87];
            if (teleportCasting)
            {
                _bookExchangeTeleportCastObserved = true;
                _bookExchangeTeleportCastEndedAt = DateTime.MinValue;
            }
            else if (_bookExchangeTeleportCastObserved && _bookExchangeTeleportCastEndedAt == DateTime.MinValue)
            {
                _bookExchangeTeleportCastEndedAt = DateTime.Now;
                _bookExchangeTeleportNextRetryAt = _bookExchangeTeleportCastEndedAt.AddSeconds(BookExchangeTeleportPostCastGraceSeconds);
            }

            if (_bookExchangeTeleportAttempts < BookExchangeTeleportMaxAttempts
                && DateTime.Now >= _bookExchangeTeleportNextRetryAt
                && !Svc.Condition[ConditionFlag.Mounted]
                && GenericHelpers.IsScreenReady()
                && CanAct)
            {
                _bookExchangeTeleportAttempts++;
                _bookExchangeTeleportNextRetryAt = DateTime.Now.AddSeconds(BookExchangeTeleportRetrySeconds);
                _bookExchangeTeleportCastObserved = false;
                _bookExchangeTeleportCastEndedAt = DateTime.MinValue;
                Teleport(BookExchangeCatalog.RevenantsTollAetheryteId);
                Service.PluginLog.Verbose($"[ZodiacBuddy/BOOK-EXCHANGE] Retrying teleport to Mor Dhona attempt={_bookExchangeTeleportAttempts}/{BookExchangeTeleportMaxAttempts}.");
            }
        }
    }

    private static Vector3? ResolveBookExchangeApproachPoint()
    {
        var position = FindGjusana()?.Position ?? BookExchangeCatalog.GjusanaPosition;
        var floorProbe = position + Vector3.UnitY * 3f;
        Vector3? Project(float radius) => NavigationGeometry.ProjectReachableGround(
            floorProbe, radius, position, radius, BookExchangeLocalLayerVerticalTolerance, out _,
            preferredLayerY: position.Y, maxVerticalDelta: BookExchangeLocalLayerVerticalTolerance,
            horizontalOrigin: position, maxHorizontalDistance: radius);

        return Project(BookExchangeApproachDistance) ?? Project(BookExchangeApproachFallbackDistance) ?? position;
    }

    private static bool BookExchangeNeedsLanding => Svc.Condition[ConditionFlag.Mounted] || Svc.Condition[ConditionFlag.InFlight];

    private void BeginBookExchangeMove()
    {
        _bookExchangeMoveStartedAt = DateTime.Now;
        _bookExchangeNpcLoadStartedAt = DateTime.MinValue;
        _bookExchangeNavmeshReadyStartedAt = DateTime.MinValue;
        _bookExchangeState = BookExchangeState.MovingToNpc;
    }

    private void StopBookExchangeNavigation()
    {
        var ownsNavigation = _bookExchangeNavPending || _bookExchangeLandingRecoveryPending
            || _restartNavigation?.Purpose == NavigationPurpose.BookExchangeTravel;
        _bookExchangeNavPending = false;
        _bookExchangeLandingRecoveryPending = false;
        _bookExchangeLandingRecoveryStartedAt = DateTime.MinValue;
        _advancedUnstuck.Cancel();
        if (ownsNavigation && VNavmesh.Enabled && VNavmesh.Path.IsRunning())
            VNavmesh.Path.Stop();
        _automationRun.ReplaceNavigation();
        _restartNavigation = null;
        StopUnstuckMonitoring();
    }

    private bool CheckBookExchangeMoveTimeout(ref DateTime startedAt, int seconds, string reason)
    {
        var now = DateTime.Now;
        if (startedAt == DateTime.MinValue)
            startedAt = now;
        if ((now - startedAt).TotalSeconds < seconds)
            return false;

        StopBookExchangeNavigation();
        FailBookExchange(reason);
        return true;
    }

    private unsafe void TickBookExchangeMovingToNpc()
    {
        if (CheckBookExchangeMoveTimeout(ref _bookExchangeMoveStartedAt, BookExchangeMoveTimeoutSeconds, "前往古·茱萨娜处超时。"))
            return;

        if (Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51] || !GenericHelpers.IsScreenReady())
            return;

        if (Svc.ClientState.TerritoryType != BookExchangeCatalog.MorDhonaTerritoryId)
        {
            StopBookExchangeNavigation();
            _bookExchangeState = BookExchangeState.Preparing;
            return;
        }

        var player = Player.Object;
        if (player == null)
            return;

        var npc = FindGjusana();
        var npcPos = npc?.Position ?? BookExchangeCatalog.GjusanaPosition;
        var distance = Vector3.Distance(player.Position, npcPos);

        if (distance <= BookExchangeInteractDistance)
        {
            _bookExchangeNavmeshReadyStartedAt = DateTime.MinValue;
            if (_bookExchangeNpcLoadStartedAt == DateTime.MinValue)
                StopBookExchangeNavigation();

            if (npc == null)
            {
                if (CheckBookExchangeMoveTimeout(ref _bookExchangeNpcLoadStartedAt, BookExchangeNpcLoadTimeoutSeconds, "等待古·茱萨娜加载超时。"))
                    return;
                _bookExchangeStatus = $"已到达{BookExchangeCatalog.GjusanaName}附近，等待 NPC 加载…";
                return;
            }

            if (BookExchangeNeedsLanding)
                _bookExchangeState = BookExchangeState.Landing;
            else
                BeginBookExchangeInteraction();
            return;
        }

        _bookExchangeNpcLoadStartedAt = DateTime.MinValue;
        if (!VNavmesh.Enabled)
        {
            FailBookExchange($"vnavmesh 未加载，无法自动前往{BookExchangeCatalog.GjusanaName}处。");
            return;
        }

        if (_bookExchangeNavPending || VNavmesh.Path.IsRunning() || VNavmesh.Nav.PathfindInProgress())
        {
            _bookExchangeNavmeshReadyStartedAt = DateTime.MinValue;
            var mode = Svc.Condition[ConditionFlag.InFlight] ? "飞行" : "步行";
            _bookExchangeStatus = $"正在{mode}前往{BookExchangeCatalog.GjusanaName}处（剩余 {distance:F1} 米）。";
            return;
        }

        if (!VNavmesh.Nav.IsReady())
        {
            if (CheckBookExchangeMoveTimeout(ref _bookExchangeNavmeshReadyStartedAt, BookExchangeNavmeshReadyTimeoutSeconds, "等待摩杜纳导航网格就绪超时。"))
                return;
            _bookExchangeStatus = $"等待{BookExchangeCatalog.MorDhonaName}导航网格就绪…";
            return;
        }

        _bookExchangeNavmeshReadyStartedAt = DateTime.MinValue;
        var approachPos = ResolveBookExchangeApproachPoint() ?? npcPos;
        var horizontalDistance = MathF.Sqrt(NavigationGeometry.HorizontalDistanceSquared(player.Position, npcPos));
        if (_bookExchangeMountFallbackToWalk
            || (!Svc.Condition[ConditionFlag.InFlight] && horizontalDistance <= BookExchangeMountFlightDistance))
        {
            _bookExchangeNavPending = true;
            _bookExchangeStatus = $"正在步行前往{BookExchangeCatalog.GjusanaName}处（剩余 {distance:F1} 米）。";
            // 已进入投影点的到达半径，但仍够不到 NPC 时，普通导航会同步返回 Arrived。
            if (!BookExchangeNeedsLanding && Vector3.Distance(player.Position, approachPos) <= 2.5f)
            {
                var remainingRange = BookExchangeInteractDistance - Vector3.Distance(npcPos, approachPos);
                // AnimusAutomationRun 会将到达半径限制为至少 0.1 米。
                if (remainingRange < 0.1f)
                {
                    FailBookExchange("可达落点离 NPC 过远，无法保证进入交互范围。");
                    return;
                }

                if (!StartSimpleMove(approachPos, fly: false, HandleBookExchangeNavigationResult,
                    NavigationPurpose.BookExchangeTravel, NavigationRestartPolicy.WalkAfterUnstuck,
                    destinationResolver: ResolveBookExchangeApproachPoint, arrivalDistance: remainingRange))
                    FailBookExchange("无法步行补齐与 NPC 的交互距离。");
                return;
            }

            if (!StartSimpleMove(approachPos, fly: false, HandleBookExchangeNavigationResult,
                NavigationPurpose.BookExchangeTravel, NavigationRestartPolicy.WalkAfterUnstuck,
                destinationResolver: ResolveBookExchangeApproachPoint, arrivalDistance: 2.5f))
                FailBookExchange($"无法规划前往{BookExchangeCatalog.GjusanaName}处的步行路线。");
            return;
        }

        if (!Svc.Condition[ConditionFlag.Mounted])
        {
            if (_bookExchangeMountRequestedAt == DateTime.MinValue)
                _bookExchangeMountRequestedAt = DateTime.Now;

            if ((DateTime.Now - _bookExchangeMountRequestedAt).TotalSeconds >= BookExchangeMountTimeoutSeconds)
            {
                _bookExchangeMountFallbackToWalk = true;
                _bookExchangeStatus = "召唤坐骑超时，改为步行前往。";
                Service.PluginLog.Warning($"[ZodiacBuddy/BOOK-EXCHANGE] Mount timed out after {BookExchangeMountTimeoutSeconds}s, walking to G'jusana.");
                return;
            }

            _bookExchangeStatus = $"正在召唤坐骑，准备飞往{BookExchangeCatalog.GjusanaName}处。";
            if (CanAct && !Svc.Condition[ConditionFlag.InCombat] && EzThrottler.Throttle("ZBR_BookExchangeMount", 1200)
                && ActionManager.Instance()->GetActionStatus(ActionType.GeneralAction, 9) == 0)
                ActionManager.Instance()->UseAction(ActionType.GeneralAction, 9);
            return;
        }

        _bookExchangeMountRequestedAt = DateTime.MinValue;
        _bookExchangeNavPending = true;
        _bookExchangeStatus = $"正在飞往{BookExchangeCatalog.GjusanaName}处（剩余 {distance:F1} 米）。";
        if (!StartSimpleMove(approachPos, fly: true, HandleBookExchangeNavigationResult,
            NavigationPurpose.BookExchangeTravel, NavigationRestartPolicy.PreserveFlight,
            destinationResolver: ResolveBookExchangeApproachPoint, arrivalDistance: 2.5f))
            FailBookExchange($"无法规划前往{BookExchangeCatalog.GjusanaName}处的飞行路线。");
    }

    private void HandleBookExchangeNavigationResult(AnimusNavigationResult result)
    {
        _bookExchangeNavPending = false;
        if (_bookExchangeState != BookExchangeState.MovingToNpc || result == AnimusNavigationResult.Cancelled)
            return;

        _restartNavigation = null;
        StopUnstuckMonitoring();
        if (result != AnimusNavigationResult.Arrived)
            FailBookExchange($"前往{BookExchangeCatalog.GjusanaName}处失败（{result.DisplayName()}）。");
        else if (BookExchangeNeedsLanding)
            _bookExchangeState = BookExchangeState.Landing;
    }

    private void ResetBookExchangeLanding()
    {
        _bookExchangeDismountRequestedAt = DateTime.MinValue;
        _bookExchangeLandingRecoveryAttempts = 0;
        _bookExchangeLandingRecoveryStartedAt = DateTime.MinValue;
        _bookExchangeLandingRecoveryPending = false;
    }

    private unsafe void TickBookExchangeLanding()
    {
        if (_bookExchangeLandingRecoveryPending)
        {
            if ((DateTime.Now - _bookExchangeLandingRecoveryStartedAt).TotalSeconds < BookExchangeLandingRecoveryTimeoutSeconds)
                return;

            StopBookExchangeNavigation();
            _bookExchangeDismountRequestedAt = DateTime.MinValue;
            Service.PluginLog.Warning($"[ZodiacBuddy/BOOK-EXCHANGE] Landing recovery {_bookExchangeLandingRecoveryAttempts} timed out, retrying dismount.");
            return;
        }

        if (Svc.Condition[ConditionFlag.BetweenAreas]
            || Svc.Condition[ConditionFlag.BetweenAreas51] || !GenericHelpers.IsScreenReady())
            return;

        var player = Player.Object;
        if (player == null)
            return;

        if (Svc.ClientState.TerritoryType != BookExchangeCatalog.MorDhonaTerritoryId)
        {
            ResetBookExchangeLanding();
            _bookExchangeState = BookExchangeState.Preparing;
            return;
        }

        if (!BookExchangeNeedsLanding)
        {
            ResetBookExchangeLanding();
            var npc = FindGjusana();
            if (npc != null && Vector3.Distance(player.Position, npc.Position) <= BookExchangeInteractDistance)
                BeginBookExchangeInteraction();
            else
                BeginBookExchangeMove();
            return;
        }

        if (_bookExchangeDismountRequestedAt == DateTime.MinValue)
            _bookExchangeDismountRequestedAt = DateTime.Now;

        if ((DateTime.Now - _bookExchangeDismountRequestedAt).TotalMilliseconds >= BookExchangeDismountRecoveryMs)
        {
            TryRecoverBookExchangeLanding(player.Position);
            return;
        }

        _bookExchangeStatus = Svc.Condition[ConditionFlag.InFlight] ? "正在降落。" : "正在下坐骑。";
        if (CanAct && EzThrottler.Throttle("ZBR_BookExchangeLandingDismount", 800))
            ActionManager.Instance()->UseAction(ActionType.Mount, 0);
    }

    private void TryRecoverBookExchangeLanding(Vector3 playerPosition)
    {
        var anchor = FindGjusana()?.Position ?? BookExchangeCatalog.GjusanaPosition;
        // ResolveNearbyGround 在基准半径上按尝试序号递增 4 米。
        while (_bookExchangeLandingRecoveryAttempts < BookExchangeLandingRecoveryMaxAttempts)
        {
            var attempt = _bookExchangeLandingRecoveryAttempts++;
            var recovery = LandingRecoveryResolver.ResolveNearbyGround(playerPosition, anchor, attempt,
                BookExchangeLandingRecoveryRadius, LandingRecoveryPreference.NearestToPlayer,
                anchor.Y, BookExchangeLocalLayerVerticalTolerance, out var error);
            if (recovery == null)
            {
                if (error != null)
                    Service.PluginLog.Warning($"[ZodiacBuddy/BOOK-EXCHANGE] Landing probe {attempt + 1} failed: {error.Message}");
                continue;
            }

            _bookExchangeLandingRecoveryStartedAt = DateTime.Now;
            _bookExchangeLandingRecoveryPending = true;
            _bookExchangeStatus = $"正在飞往附近可降落的位置（{attempt + 1}/{BookExchangeLandingRecoveryMaxAttempts}）。";
            if (!StartSimpleMove(recovery.Value, fly: true, HandleBookExchangeLandingRecoveryNavigationResult,
                NavigationPurpose.BookExchangeTravel, NavigationRestartPolicy.PreserveFlight))
            {
                _bookExchangeLandingRecoveryPending = false;
                FailBookExchange("无法规划前往备用落点的飞行路线。");
            }
            return;
        }

        FailBookExchange($"已尝试 {BookExchangeLandingRecoveryMaxAttempts} 次寻找落点，仍无法降落或下坐骑。");
    }

    private void HandleBookExchangeLandingRecoveryNavigationResult(AnimusNavigationResult result)
    {
        _bookExchangeLandingRecoveryStartedAt = DateTime.MinValue;
        _bookExchangeLandingRecoveryPending = false;
        if (_bookExchangeState != BookExchangeState.Landing || result == AnimusNavigationResult.Cancelled)
            return;

        _restartNavigation = null;
        StopUnstuckMonitoring();
        _bookExchangeDismountRequestedAt = DateTime.MinValue;
        if (result != AnimusNavigationResult.Arrived)
            Service.PluginLog.Warning($"[ZodiacBuddy/BOOK-EXCHANGE] Landing recovery navigation ended with {result.DisplayName()}, retrying dismount.");
    }

    private void BeginBookExchangeInteraction()
    {
        _bookExchangeState = BookExchangeState.Interacting;
        _bookExchangeInteractStartedAt = DateTime.Now;
        _bookExchangeStatus = $"正在与{BookExchangeCatalog.GjusanaName}对话兑换下一卷黄道文书。";
    }

    private unsafe void TickBookExchangeInteracting()
    {
        if (TryGetAcquiredIncompleteBook(out var acquiredBookId, out var acquiredBook))
        {
            if (_bookExchangeExpectedBookId != 0 && acquiredBookId != _bookExchangeExpectedBookId)
                Service.PluginLog.Warning($"[ZodiacBuddy/BOOK-EXCHANGE] Expected bookId={_bookExchangeExpectedBookId}, acquired bookId={acquiredBookId}. Continuing with '{acquiredBook.Name}'.");

            ResetBookExchangeSelection();
            _bookExchangeAcquiredBookId = acquiredBookId;
            _bookExchangeUiClosedAt = DateTime.MinValue;
            _bookExchangeClosingUiStartedAt = DateTime.Now;
            _bookExchangeState = BookExchangeState.ClosingUi;
            _bookExchangeStatus = $"已兑换{acquiredBook.Name}，等待对话结束。";
            Service.PluginLog.Verbose($"[ZodiacBuddy/BOOK-EXCHANGE] Detected newly acquired bookId={acquiredBookId} name='{acquiredBook.Name}'; closing dialogue.");
            return;
        }

        if (_bookExchangeInteractStartedAt != DateTime.MinValue
            && (DateTime.Now - _bookExchangeInteractStartedAt).TotalSeconds >= BookExchangeInteractTimeoutSeconds)
        {
            FailBookExchange($"与{BookExchangeCatalog.GjusanaName}交互超时，未能领取下一卷黄道文书。");
            return;
        }

        if (TryDriveBookExchangeTalk())
        {
            _bookExchangeLastUiActivityAt = DateTime.Now;
            return;
        }

        if (GenericHelpers.TryGetAddonByName<AtkUnitBase>("SelectYesno", out var yesNo) && yesNo != null && GenericHelpers.IsAddonReady(yesNo))
        {
            _bookExchangeLastUiActivityAt = DateTime.Now;
            DriveBookExchangeYesNo(new AddonMaster.SelectYesno(yesNo));
            return;
        }

        if (GenericHelpers.TryGetAddonByName<AtkUnitBase>("SelectString", out var selectString) && selectString != null && GenericHelpers.IsAddonReady(selectString))
        {
            _bookExchangeLastUiActivityAt = DateTime.Now;
            DriveBookExchangeSelectString(new AddonMaster.SelectString(selectString));
            return;
        }

        if (GenericHelpers.TryGetAddonByName<AtkUnitBase>("SelectIconString", out var selectIconString) && selectIconString != null && GenericHelpers.IsAddonReady(selectIconString))
        {
            _bookExchangeLastUiActivityAt = DateTime.Now;
            DriveBookExchangeSelectIconString(new AddonMaster.SelectIconString(selectIconString));
            return;
        }

        if (Svc.Condition[ConditionFlag.OccupiedInQuestEvent])
        {
            _bookExchangeLastUiActivityAt = DateTime.Now;
            return;
        }

        if (_bookExchangePendingOutcome == BookExchangePendingOutcome.AllBooksCompleted)
        {
            _bookExchangeState = BookExchangeState.AllBooksCompleted;
            _bookExchangeStatus = "当前装备的魂晶武器已完成全部黄道文书。";
            return;
        }

        if (_bookExchangePendingOutcome == BookExchangePendingOutcome.Failed)
        {
            FailBookExchange(string.IsNullOrWhiteSpace(_bookExchangePendingFailureMessage)
                ? $"无法从{BookExchangeCatalog.GjusanaName}处兑换下一卷黄道文书。"
                : _bookExchangePendingFailureMessage);
            return;
        }

        var now = DateTime.Now;
        if ((_bookExchangeLastYesNoConfirmedAt != DateTime.MinValue
                && (now - _bookExchangeLastYesNoConfirmedAt).TotalMilliseconds < BookExchangePostYesNoInteractCooldownMs)
            || (_bookExchangeLastUiActivityAt != DateTime.MinValue
                && (now - _bookExchangeLastUiActivityAt).TotalMilliseconds < BookExchangePostUiInteractCooldownMs))
        {
            return;
        }

        var npc = FindGjusana();
        if (npc == null)
        {
            _bookExchangeStatus = $"等待{BookExchangeCatalog.GjusanaName}加载…";
            return;
        }

        var player = Player.Object;
        if (player == null)
            return;

        if (Vector3.Distance(player.Position, npc.Position) > BookExchangeInteractDistance)
        {
            BeginBookExchangeMove();
            return;
        }

        if (BookExchangeNeedsLanding)
        {
            _bookExchangeState = BookExchangeState.Landing;
            return;
        }

        if (EzThrottler.Throttle("ZBR_BookExchangeInteract", 1200))
        {
            if (!_bookExchangePendingBranchSwitch)
                ResetBookExchangeSelection();

            TargetSystem.Instance()->Target = (GameObject*)npc.Address;
            TargetSystem.Instance()->InteractWithObject((GameObject*)npc.Address, false);
            Service.PluginLog.Verbose($"[ZodiacBuddy/BOOK-EXCHANGE] Interacted with '{npc.Name.TextValue}' (BaseId={npc.BaseId}).");
        }
    }

    private unsafe void TickBookExchangeClosingUi()
    {
        if ((DateTime.Now - _bookExchangeClosingUiStartedAt).TotalSeconds >= BookExchangeClosingUiTimeoutSeconds)
        {
            FailBookExchange("已领取新黄道文书，但对话界面未能自动关闭，请手动关闭对话后重新启动。");
            return;
        }

        if (TryDriveBookExchangeTalk())
        {
            _bookExchangeUiClosedAt = DateTime.MinValue;
            return;
        }

        if (GenericHelpers.TryGetAddonByName<AtkUnitBase>("SelectString", out var selectString) && selectString != null && GenericHelpers.IsAddonReady(selectString))
        {
            SelectCancelEntry(new AddonMaster.SelectString(selectString));
            _bookExchangeUiClosedAt = DateTime.MinValue;
            return;
        }

        if (GenericHelpers.TryGetAddonByName<AtkUnitBase>("SelectIconString", out var selectIconString) && selectIconString != null && GenericHelpers.IsAddonReady(selectIconString))
        {
            selectIconString->Close(true);
            _bookExchangeUiClosedAt = DateTime.MinValue;
            return;
        }

        if (Svc.Condition[ConditionFlag.OccupiedInQuestEvent])
        {
            _bookExchangeUiClosedAt = DateTime.MinValue;
            return;
        }

        if (_bookExchangeUiClosedAt == DateTime.MinValue)
        {
            _bookExchangeUiClosedAt = DateTime.Now;
            return;
        }

        if ((DateTime.Now - _bookExchangeUiClosedAt).TotalMilliseconds < BookExchangeUiSettleMs)
            return;

        _bookExchangeState = BookExchangeState.Acquired;
    }

    private unsafe bool TryDriveBookExchangeTalk()
    {
        if (!GenericHelpers.TryGetAddonByName<AtkUnitBase>("Talk", out var talkBase) || talkBase == null || !GenericHelpers.IsAddonReady(talkBase))
            return false;

        var talkText = ReadTalkAddonText((AddonTalk*)talkBase);
        if (!string.IsNullOrWhiteSpace(talkText))
            InspectBookExchangeTalkText(talkText);

        if (EzThrottler.Throttle("ZBR_BookExchangeTalk", 350))
            new AddonMaster.Talk(talkBase).Click();
        return true;
    }

    private void InspectBookExchangeTalkText(string talkText)
    {
        if (_bookExchangeState != BookExchangeState.Interacting)
            return;

        if (BookExchangeCatalog.IsAllBooksCompleteText(talkText))
        {
            MarkBookExchangeBranchComplete();
            return;
        }

        if (BookExchangeCatalog.IsInsufficientPoeticsText(talkText))
        {
            _bookExchangePendingOutcome = BookExchangePendingOutcome.Failed;
            _bookExchangePendingFailureMessage = $"亚拉戈诗学神典石不足（每卷需要 {BookExchangeCatalog.BookPoeticsCost} 个），无法兑换下一卷黄道文书。";
            return;
        }

        if (BookExchangeCatalog.IsNoAtmaWeaponText(talkText))
        {
            _bookExchangePendingOutcome = BookExchangePendingOutcome.Failed;
            _bookExchangePendingFailureMessage = "请先装备“上古武器·魂晶”，再与古·茱萨娜交换黄道文书。";
            return;
        }

        if (BookExchangeCatalog.IsHoldingUnfinishedBookText(talkText))
        {
            _bookExchangePendingOutcome = BookExchangePendingOutcome.Failed;
            _bookExchangePendingFailureMessage = "当前仍有未完成的黄道文书，需先完成或手动放弃后再兑换新文书。";
            return;
        }

        if (BookExchangeCatalog.IsCategoryCompleteText(talkText) && _bookExchangeLastSelectedCategory != BookExchangeCategory.Unknown)
        {
            _bookExchangeCompletedCategories.Add((_bookExchangeCurrentPldBranch, _bookExchangeLastSelectedCategory));
            _bookExchangeExpectedBookId = 0;
            _bookExchangeLastSelectedCategory = BookExchangeCategory.Unknown;
        }
    }

    private void DriveBookExchangeYesNo(AddonMaster.SelectYesno master)
    {
        if (!EzThrottler.Throttle("ZBR_BookExchangeYesNo", 700))
            return;

        var prompt = master.Text;
        var hasSelection = _bookExchangeExpectedBookId != 0 && _bookExchangeLastSelectedCategory != BookExchangeCategory.Unknown;
        if (!hasSelection || _bookExchangePendingOutcome != BookExchangePendingOutcome.None
            || !BookExchangeCatalog.IsBookExchangeConfirmYesNoText(prompt, _bookExchangeExpectedBookId))
        {
            Service.PluginLog.Warning($"[ZodiacBuddy/BOOK-EXCHANGE] Declining SelectYesno prompt='{prompt}' expectedBookId={_bookExchangeExpectedBookId} outcome={_bookExchangePendingOutcome}.");
            _bookExchangePendingOutcome = BookExchangePendingOutcome.Failed;
            _bookExchangePendingFailureMessage = BookExchangeCatalog.IsMismatchAbandonYesNoText(prompt)
                ? "当前持有的黄道文书与所装备武器进度不符，为防止误丢弃进度已停止自动换书。"
                : "未能识别兑换确认框，已拒绝并停止自动换书。";
            master.No();
            return;
        }

        Service.PluginLog.Verbose($"[ZodiacBuddy/BOOK-EXCHANGE] Confirming book exchange SelectYesno prompt='{prompt}'.");
        _bookExchangeLastYesNoConfirmedAt = DateTime.Now;
        master.Yes();
    }

    private unsafe void DriveBookExchangeSelectIconString(AddonMaster.SelectIconString master)
    {
        if (master.Entries.Length == 0 || !EzThrottler.Throttle("ZBR_BookExchangeSelectIconString", 700))
            return;

        if (_bookExchangePendingOutcome != BookExchangePendingOutcome.None)
        {
            master.Addon->Close(true);
            return;
        }

        foreach (var entry in master.Entries)
        {
            if (!BookExchangeCatalog.IsGetNoteMenuEntry(entry.Text))
                continue;

            Service.PluginLog.Verbose($"[ZodiacBuddy/BOOK-EXCHANGE] Selecting NPC option index={entry.Index} '{entry.Text}'.");
            entry.Select();
            return;
        }

        var entries = string.Join(" | ", master.Entries.Select(entry => $"{entry.Index}:'{entry.Text}'"));
        Service.PluginLog.Warning($"[ZodiacBuddy/BOOK-EXCHANGE] Could not find book exchange option in SelectIconString. Entries: {entries}");
        _bookExchangePendingOutcome = BookExchangePendingOutcome.Failed;
        _bookExchangePendingFailureMessage = $"在{BookExchangeCatalog.GjusanaName}的对话选项中未找到“交换黄道文书”，请确认已完成前置任务“黄道文书”。";
        master.Addon->Close(true);
    }

    private void DriveBookExchangeSelectString(AddonMaster.SelectString master)
    {
        if (master.Entries.Length == 0 || !EzThrottler.Throttle("ZBR_BookExchangeSelectString", 700))
            return;

        if (_bookExchangePendingOutcome != BookExchangePendingOutcome.None)
        {
            SelectCancelEntry(master);
            return;
        }

        AddonMaster.SelectString.Entry? pldWeaponEntry = null;
        AddonMaster.SelectString.Entry? pldSubWeaponEntry = null;
        foreach (var entry in master.Entries)
        {
            if (pldWeaponEntry == null && BookExchangeCatalog.IsPldWeaponMenuEntry(entry.Text))
                pldWeaponEntry = entry;
            else if (pldSubWeaponEntry == null && BookExchangeCatalog.IsPldSubWeaponMenuEntry(entry.Text))
                pldSubWeaponEntry = entry;
        }

        if (pldWeaponEntry != null || pldSubWeaponEntry != null)
        {
            var branch = ChooseBookExchangeBranch();
            if (branch == BookExchangePaladinBranch.None)
            {
                _bookExchangePendingOutcome = BookExchangePendingOutcome.AllBooksCompleted;
                SelectCancelEntry(master);
                return;
            }

            var selected = branch == BookExchangePaladinBranch.Sword ? pldWeaponEntry : pldSubWeaponEntry;
            if (selected is not { } branchEntry)
            {
                FailBookExchangeMenu(master, "未找到待兑换的骑士剑盾分支。");
                return;
            }

            _bookExchangeCurrentPldBranch = branch;
            _bookExchangePendingBranchSwitch = false;
            _bookExchangeExpectedBookId = 0;
            _bookExchangeLastSelectedCategory = BookExchangeCategory.Unknown;
            Service.PluginLog.Verbose($"[ZodiacBuddy/BOOK-EXCHANGE] Selecting Paladin {branch} branch index={branchEntry.Index} '{branchEntry.Text}'.");
            branchEntry.Select();
            return;
        }

        var sawProgressEntry = false;
        BookExchangeCandidate? best = null;
        foreach (var entry in master.Entries)
        {
            if (BookExchangeCatalog.IsCancelMenuEntry(entry.Text))
                continue;

            var category = BookExchangeCatalog.IdentifyBookCategory(entry.Text);
            if (!BookExchangeCatalog.TryParseBookProgress(entry.Text, out var completed, out var total))
            {
                if (category != BookExchangeCategory.Unknown || entry.Text.Contains('/') || entry.Text.Contains('／'))
                {
                    FailBookExchangeMenu(master, BookExchangeUnrecognizedMenu);
                    return;
                }
                continue;
            }

            sawProgressEntry = true;
            if (category == BookExchangeCategory.Unknown || !BookExchangeCatalog.IsValidBookCategoryTotal(category, total))
            {
                FailBookExchangeMenu(master, BookExchangeUnrecognizedMenu);
                return;
            }

            if (completed == total)
                continue;

            if (!BookExchangeCatalog.TryResolveNextBook(category, completed, total, out var nextBookId, out var priorityRank))
            {
                FailBookExchangeMenu(master, BookExchangeUnrecognizedMenu);
                return;
            }

            if (_bookExchangeCompletedCategories.Contains((_bookExchangeCurrentPldBranch, category)))
                continue;

            if (best == null || priorityRank < best.Value.PriorityRank)
                best = new BookExchangeCandidate(entry.Index, category, nextBookId, priorityRank);
        }

        if (!sawProgressEntry)
        {
            FailBookExchangeMenu(master, BookExchangeUnrecognizedMenu);
            return;
        }

        if (best is not { } chosen)
        {
            MarkBookExchangeBranchComplete();
            SelectCancelEntry(master);
            return;
        }

        if (ShouldSwitchBookExchangeBranch(chosen))
        {
            _bookExchangePendingBranchSwitch = true;
            SelectCancelEntry(master);
            return;
        }

        var poetics = BookExchangeCatalog.GetPoeticsCount();
        if (poetics < BookExchangeCatalog.BookPoeticsCost)
        {
            _bookExchangePendingOutcome = BookExchangePendingOutcome.Failed;
            _bookExchangePendingFailureMessage = poetics < 0
                ? "无法读取亚拉戈诗学神典石数量，已停止自动换书。"
                : $"亚拉戈诗学神典石不足（当前 {poetics}/{BookExchangeCatalog.BookPoeticsCost}），无法兑换下一卷黄道文书。";
            SelectCancelEntry(master);
            return;
        }

        var chosenEntry = master.Entries.First(entry => entry.Index == chosen.EntryIndex);
        _bookExchangeExpectedBookId = chosen.NextBookId;
        _bookExchangeLastSelectedCategory = chosen.Category;
        _bookExchangeStatus = $"正在兑换：{chosenEntry.Text}";
        Service.PluginLog.Verbose($"[ZodiacBuddy/BOOK-EXCHANGE] Selecting '{chosenEntry.Text}' index={chosen.EntryIndex} book={BookExchangeCatalog.GetBookShortName(chosen.NextBookId)} priorityRank={chosen.PriorityRank}.");
        chosenEntry.Select();
    }

    private BookExchangePaladinBranch ChooseBookExchangeBranch()
    {
        if (!_bookExchangePaladinSwordComplete && !_bookExchangePaladinSwordScanned)
            return BookExchangePaladinBranch.Sword;
        if (!_bookExchangePaladinShieldComplete && !_bookExchangePaladinShieldScanned)
            return BookExchangePaladinBranch.Shield;

        if (_bookExchangePaladinSwordComplete)
            return _bookExchangePaladinShieldComplete ? BookExchangePaladinBranch.None : BookExchangePaladinBranch.Shield;
        if (_bookExchangePaladinShieldComplete)
            return BookExchangePaladinBranch.Sword;

        return BookExchangeCatalog.GetBookPriorityRank(_bookExchangePaladinSwordBestBookId)
            <= BookExchangeCatalog.GetBookPriorityRank(_bookExchangePaladinShieldBestBookId)
            ? BookExchangePaladinBranch.Sword : BookExchangePaladinBranch.Shield;
    }

    private bool ShouldSwitchBookExchangeBranch(BookExchangeCandidate best)
    {
        switch (_bookExchangeCurrentPldBranch)
        {
            case BookExchangePaladinBranch.Sword:
                _bookExchangePaladinSwordScanned = true;
                _bookExchangePaladinSwordBestBookId = best.NextBookId;
                if (_bookExchangePaladinShieldComplete)
                    return false;
                if (!_bookExchangePaladinShieldScanned)
                    return best.NextBookId == 0 || best.PriorityRank > BookExchangeCatalog.GetPaladinShieldMinimumPriorityRank();
                return _bookExchangePaladinShieldBestBookId != 0
                    && BookExchangeCatalog.GetBookPriorityRank(_bookExchangePaladinShieldBestBookId) < best.PriorityRank;

            case BookExchangePaladinBranch.Shield:
                _bookExchangePaladinShieldScanned = true;
                _bookExchangePaladinShieldBestBookId = best.NextBookId;
                return !_bookExchangePaladinSwordComplete && (!_bookExchangePaladinSwordScanned
                    || (_bookExchangePaladinSwordBestBookId != 0
                        && BookExchangeCatalog.GetBookPriorityRank(_bookExchangePaladinSwordBestBookId) < best.PriorityRank));

            default:
                return false;
        }
    }

    private void MarkBookExchangeBranchComplete()
    {
        _bookExchangeLastSelectedCategory = BookExchangeCategory.Unknown;
        _bookExchangeExpectedBookId = 0;
        switch (_bookExchangeCurrentPldBranch)
        {
            case BookExchangePaladinBranch.Sword:
                _bookExchangePaladinSwordScanned = true;
                _bookExchangePaladinSwordBestBookId = 0;
                _bookExchangePaladinSwordComplete = true;
                break;
            case BookExchangePaladinBranch.Shield:
                _bookExchangePaladinShieldScanned = true;
                _bookExchangePaladinShieldBestBookId = 0;
                _bookExchangePaladinShieldComplete = true;
                break;
        }

        if (_bookExchangeCurrentPldBranch != BookExchangePaladinBranch.None
            && (!_bookExchangePaladinSwordComplete || !_bookExchangePaladinShieldComplete))
        {
            _bookExchangePendingBranchSwitch = _bookExchangePendingOutcome == BookExchangePendingOutcome.None;
            return;
        }

        _bookExchangePendingBranchSwitch = false;
        _bookExchangePendingOutcome = BookExchangePendingOutcome.AllBooksCompleted;
        Service.PluginLog.Verbose("[ZodiacBuddy/BOOK-EXCHANGE] All books complete for the equipped Atma weapon.");
    }

    private void FailBookExchangeMenu(AddonMaster.SelectString master, string message)
    {
        var entries = string.Join(" | ", master.Entries.Select(entry => $"{entry.Index}:'{entry.Text}'"));
        Service.PluginLog.Warning($"[ZodiacBuddy/BOOK-EXCHANGE] {message} Entries: {entries}");
        _bookExchangePendingOutcome = BookExchangePendingOutcome.Failed;
        _bookExchangePendingFailureMessage = message;
        SelectCancelEntry(master);
    }

    private static unsafe void SelectCancelEntry(AddonMaster.SelectString master)
    {
        if (master.Entries.Length == 0)
            return;

        foreach (var entry in master.Entries)
        {
            if (BookExchangeCatalog.IsCancelMenuEntry(entry.Text))
            {
                entry.Select();
                return;
            }
        }

        master.Addon->Close(true);
    }

    private unsafe bool TryGetAcquiredIncompleteBook(out uint bookId, out BraveBook book)
    {
        bookId = 0;
        book = default;
        var relicNote = RelicNote.Instance();
        if (relicNote == null || relicNote->RelicNoteId == 0)
            return false;

        if (!BraveBook.TryGetValue(relicNote->RelicNoteId, out var candidate))
            return false;

        var total = CountBookObjectives(candidate);
        if (total <= 0)
            return false;

        var completed = CountCompletedBookObjectives(relicNote, candidate);
        if (completed >= total)
            return false;

        if (relicNote->RelicNoteId == _bookExchangePreviousBookId && !_bookExchangePreviousBookWasComplete)
            return false;

        bookId = relicNote->RelicNoteId;
        book = candidate;
        return true;
    }

    private static unsafe string ReadTalkAddonText(AddonTalk* talk)
    {
        if (talk == null)
            return string.Empty;

        var body = talk->AtkTextNode228 != null
            ? GenericHelpers.ReadSeString(&talk->AtkTextNode228->NodeText).GetText().Trim()
            : string.Empty;
        var speaker = talk->AtkTextNode220 != null
            ? GenericHelpers.ReadSeString(&talk->AtkTextNode220->NodeText).GetText().Trim()
            : string.Empty;

        if (string.IsNullOrEmpty(speaker))
            return body;
        if (string.IsNullOrEmpty(body))
            return speaker;
        return $"{speaker}: {body}";
    }

    private static bool IsNearGjusanaArea()
    {
        if (Svc.ClientState.TerritoryType != BookExchangeCatalog.MorDhonaTerritoryId)
            return false;

        var player = Player.Object;
        return player != null && Vector3.Distance(player.Position, BookExchangeCatalog.GjusanaPosition) <= BookExchangeLocalWalkThreshold;
    }

    private static IGameObject? FindGjusana()
    {
        var npcName = BookExchangeCatalog.GjusanaName;
        var player = Player.Object;
        IGameObject? best = null;
        var bestDistance = float.MaxValue;

        foreach (var obj in Svc.Objects)
        {
            if (obj.Address == nint.Zero || !obj.IsTargetable)
                continue;

            var matches = obj.BaseId == BookExchangeCatalog.GjusanaBaseId
                || (!string.IsNullOrEmpty(npcName) && obj.Name.TextValue.Equals(npcName, StringComparison.OrdinalIgnoreCase));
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

    private void TickBookExchangeCombatCleanup()
    {
        if (!_bookExchangeCombatCleanupActive)
        {
            _bookExchangeCombatCleanupActive = true;
            Service.PluginLog.Verbose("[ZodiacBuddy/BOOK-EXCHANGE] Clearing combat aggro before teleporting to Mor Dhona.");
        }

        TargetingHelper.PromoteAggroingEnemy();
        if (EzThrottler.Throttle("ZBR_BookExchangeCombatRsr", 1500))
            RSRIPC.TrySetOperatingMode(RotationSolverOperatingMode.Manual);
    }

    private void StopBookExchangeCombatCleanup()
    {
        if (!_bookExchangeCombatCleanupActive)
            return;

        _bookExchangeCombatCleanupActive = false;
        RSRIPC.TrySetOperatingMode(RotationSolverOperatingMode.Off);
    }

    private void FailBookExchange(string message)
    {
        StopBookExchangeCombatCleanup();
        _bookExchangeNavPending = false;
        _bookExchangeFailureReason = message;
        _bookExchangeStatus = message;
        _bookExchangeState = BookExchangeState.Failed;
        Service.PluginLog.Warning($"[ZodiacBuddy/BOOK-EXCHANGE] {message}");
    }
}
