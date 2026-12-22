using Dalamud.Game.ClientState.Fates;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons.DalamudServices;
using ECommons.GameHelpers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ZodiacBuddy.Stages.Animus.Data;
using ZodiacBuddy.Systems.Combat;
using ZodiacBuddy.Systems.Fates;

namespace ZodiacBuddy.Stages.Animus;

internal partial class AnimusManager
{
    private const float GrinderBossMaxHpRatio = 2.5f;
    private const double GrinderRsrTargetReacquireGraceMs = 750d;
    private const double GrinderRsrStartupSettleMs = 600d;
    private const double GrinderMacroTargetCommitMs = 500d;
    private const byte GrinderMultiPullStopProgressPercent = 90;
    private const double GrinderMultiPullCandidateTimeoutMs = 7000d;
    private const double GrinderMultiPullProbeSettleMs = 1200d;
    private const double GrinderMultiPullRetrySuppressMs = 3000d;
    private const double GrinderMultiPullPressureLossDebounceMs = 350d;
    private const double GrinderMultiPullRetentionRecoveryMs = 5000d;
    private const float GrinderForlornPriorityRadius = 25f;
    private const uint ForlornNameId = 6737;
    private const uint ForlornMaidenNameId = 6738;

    private Vector3? _experimentalGrinderPackAnchor;
    private readonly HashSet<ulong> _experimentalGrinderPullProtectedThreatIds = new();
    private DateTime _experimentalGrinderPullPressureLossSince = DateTime.MinValue;
    private ulong _experimentalGrinderPullPressureLostId;
    private DateTime _experimentalGrinderRetentionHoldUntil = DateTime.MinValue;
    private int _experimentalGrinderAdaptivePackCeiling;

    private bool EnsureExperimentalGrinderRsrStartupSettled(
        IFate fate,
        IReadOnlyList<IBattleNpc> enemies,
        ExperimentalGrinderCombatPolicy combatPolicy,
        RotationSolverTargetingType targetingType,
        DateTime now)
    {
        if (_experimentalGrinderRsrStartupHandoffCompleted)
            return true;

        if (GetCurrentFateId() != fate.FateId)
        {
            _experimentalGrinderRsrStartupConfirmedSince = DateTime.MinValue;
            _fateContext.AutomationStatus =
                $"实验性连刷正在确认已参加危命任务（{fate.FateId}），随后启用 RSR AutoDuty。";
            return false;
        }

        if (_experimentalGrinderRsrStartupConfirmedSince == DateTime.MinValue)
            _experimentalGrinderRsrStartupConfirmedSince = now;

        var elapsedMs = (now - _experimentalGrinderRsrStartupConfirmedSince).TotalMilliseconds;
        if (elapsedMs < GrinderRsrStartupSettleMs)
        {
            _fateContext.AutomationStatus =
                $"已确认参战，等待 {GrinderRsrStartupSettleMs - elapsedMs:F0} 毫秒再启用 RSR AutoDuty，避免误选任务范围外的敌人。";
            return false;
        }

        var handoffTarget = GetCurrentExperimentalGrinderTarget(fate.FateId)
            ?? SelectExperimentalGrinderSeedTarget(enemies, combatPolicy);
        var existingTarget = Svc.Targets.Target as IBattleNpc;
        if (handoffTarget != null
            && (existingTarget == null || !FateTargeting.IsFateEnemy(existingTarget, fate.FateId)))
        {
            Svc.Targets.Target = handoffTarget;
            Service.PluginLog.Verbose($"[ZodiacBuddy/GRINDER-COMBAT] Seeded startup target '{handoffTarget.Name.TextValue}' ({handoffTarget.GameObjectId}), targeting={targetingType}.");
        }

        _experimentalGrinderRsrStartupHandoffCompleted = true;
        return true;
    }

    private bool TryDriveExperimentalGrinderCombat(IFate fate)
    {
        if (!IsExperimentalGrinderCombatEligibleFate(fate))
        {
            if (_experimentalGrinderTargetFreelyActive || _fateRotationSolver.IsAutoDutyOwned)
            {
                var reason = _fateContext.Request.Purpose != FateExecutionPurpose.GeneralGrinder
                    || !Service.Configuration.FateGrinder.ExperimentalCombat
                        ? "当前模式未启用实验性连刷战斗"
                        : "此任务有专用战斗方式，沿用原执行逻辑";
                ReleaseExperimentalGrinderCombatSession(reason, true);
            }
            return false;
        }

        if (!EnsureExperimentalGrinderPresetReady(out var presetDetail))
        {
            ReleaseExperimentalGrinderCombatSession("未启用所需的 RSR 连刷预设", true);
            LogExperimentalGrinderFallbackOnce(
                "rsr-preset",
                $"危命任务（{fate.FateId}）所需的 RSR 连刷预设未启用。{presetDetail}");
            return false;
        }

        var enemies = GetLoadedGrinderFateEnemies(fate.FateId);
        if (enemies.Count == 0)
            return DriveExperimentalGrinderNoObjectiveTargets(fate);

        var combatPolicy = ClassifyExperimentalGrinderCombat(enemies);
        var targetingType = combatPolicy == ExperimentalGrinderCombatPolicy.Boss
            ? RotationSolverTargetingType.HighMaxHP
            : RotationSolverTargetingType.Nearest;

        var now = DateTime.Now;
        if (!EnsureExperimentalGrinderRsrStartupSettled(fate, enemies, combatPolicy, targetingType, now))
            return true;

        if (!EnsureExperimentalGrinderRotationSolver(targetingType))
        {
            ReleaseExperimentalGrinderCombatSession("无法启用 RSR AutoDuty 模式或自由选敌", true);
            LogExperimentalGrinderFallbackOnce(
                "rsr-auto-mode",
                $"危命任务（{fate.FateId}）无法启用 RSR AutoDuty 模式或自由选敌。");
            return false;
        }

        foreach (var enemy in enemies)
            _fateContext.KnownCombatEnemyIds.Add(enemy.GameObjectId);

        now = DateTime.Now;
        var target = GetCurrentExperimentalGrinderTarget(fate.FateId);
        if (target == null)
        {
            if (Svc.Targets.Target is IBattleNpc invalidTarget
                && FateTargeting.IsAttackableEnemy(invalidTarget)
                && !FateTargeting.IsFateEnemy(invalidTarget, fate.FateId))
            {
                target = SelectExperimentalGrinderSeedTarget(enemies, combatPolicy);
                if (target != null)
                {
                    Svc.Targets.Target = target;
                    _experimentalGrinderRsrTargetMissingSince = DateTime.MinValue;
                    ClearExperimentalGrinderMacroTargetCandidate();
                    Service.PluginLog.Verbose($"[ZodiacBuddy/GRINDER-COMBAT] Replaced outside-FATE target '{invalidTarget.Name.TextValue}' with '{target.Name.TextValue}' ({target.GameObjectId}).");
                }
            }
            else
            {
                if (_experimentalGrinderRsrTargetMissingSince == DateTime.MinValue)
                {
                    _experimentalGrinderRsrTargetMissingSince = now;
                    _fateContext.CombatTargetId = 0;
                    _fateCombatEngagement.Reset();
                    _experimentalGrinderMacroAnchorId = 0;
                    ClearExperimentalGrinderMacroTargetCandidate();
                    if (_fateContext.NavigationActive && _fateContext.NavigationIntent == FateNavigationIntent.CombatTarget)
                        StopFateOwnedNavigation();

                }

                var missingMs = (now - _experimentalGrinderRsrTargetMissingSince).TotalMilliseconds;
                if (missingMs < GrinderRsrTargetReacquireGraceMs)
                {
                    _fateContext.AutomationStatus =
                        $"等待 RSR 选择下一个任务目标（{GrinderRsrTargetReacquireGraceMs - missingMs:F0} 毫秒），ZBR 暂不选敌。";
                    return true;
                }

                target = SelectExperimentalGrinderSeedTarget(enemies, combatPolicy);
                if (target != null)
                {
                    Svc.Targets.Target = target;
                    _experimentalGrinderRsrTargetMissingSince = DateTime.MinValue;
                    Service.PluginLog.Verbose($"[ZodiacBuddy/GRINDER-COMBAT] Seeded fallback target '{target.Name.TextValue}' ({target.GameObjectId}) after {missingMs:F0}ms.");
                }
            }
        }
        else if (_experimentalGrinderRsrTargetMissingSince != DateTime.MinValue)
        {
            _experimentalGrinderRsrTargetMissingSince = DateTime.MinValue;
        }

        if (target == null)
        {
            return DriveExperimentalGrinderNoObjectiveTargets(fate);
        }

        var player = Player.Object!;
        var actualThreatIds = FateTargeting.GetCurrentFateThreatIds(fate.FateId);
        RefreshExperimentalGrinderPackAnchor(fate, combatPolicy, player, actualThreatIds);

        if (_experimentalGrinderPullCandidateId == 0
            && Service.Configuration.FateGrinder.MultiPullEnabled
            && combatPolicy == ExperimentalGrinderCombatPolicy.GenericPack
            && actualThreatIds.Count > 0
            && !actualThreatIds.Contains(target.GameObjectId)
            && !IsForlorn(target))
        {
            if (TryStartExperimentalGrinderMultiPull(fate, enemies, target, combatPolicy, player, false, out var retentionPullStatus))
            {
                _fateContext.AutomationStatus = retentionPullStatus;
                return true;
            }

            if (_experimentalGrinderPullCandidateId != 0)
            {
                StopFateOwnedNavigation();
                _experimentalGrinderMacroAnchorId = 0;
                ClearExperimentalGrinderMacroTargetCandidate();
                _fateContext.AutomationStatus =
                    $"暂缓拉怪（{_experimentalGrinderPullHoldReason}）。RSR 保持运行，BMR 和 vnav 暂不跟随目标。";
                return true;
            }

            var rejectedTarget = target;
            var retentionReason = BuildExperimentalGrinderRsrRetentionReason(
                rejectedTarget,
                enemies,
                actualThreatIds,
                Service.Configuration.FateGrinder.EffectiveMultiPullRadius);
            var retainedTarget = RestoreExperimentalGrinderRetainedPackTarget(
                fate.FateId,
                actualThreatIds,
                rejectedTarget.GameObjectId,
                retentionReason);

            StopFateOwnedNavigation();
            _experimentalGrinderMacroAnchorId = 0;
            ClearExperimentalGrinderMacroTargetCandidate();

            if (retainedTarget != null)
            {
                target = retainedTarget;
                Service.PluginLog.Verbose($"[ZodiacBuddy/GRINDER-PULL] Kept retained pressure instead of chasing '{rejectedTarget.Name.TextValue}': {retentionReason}.");
            }
            else
            {
                _fateContext.AutomationStatus =
                    $"仍有敌人在交战，暂不追击尚未参战的{rejectedTarget.Name.TextValue}。";
                return true;
            }
        }

        _fateContext.NoCombatTargetSince = DateTime.MinValue;
        _fateContext.CombatTargetId = target.GameObjectId;
        _fateContext.KnownCombatEnemyIds.Add(target.GameObjectId);
        _fateCombatEngagement.Reset();

        var horizontalDistance = MathF.Sqrt(NavigationGeometry.HorizontalDistanceSquared(player.Position, target.Position));
        var macroHandoffDistance = GetFateCombatMacroHandoffDistance(target);
        if (_experimentalGrinderPullCandidateId != 0)
        {
            if (TryStartExperimentalGrinderMultiPull(fate, enemies, target, combatPolicy, player, true, out var committedPullStatus))
            {
                _fateContext.AutomationStatus = committedPullStatus;
                return true;
            }

            if (_experimentalGrinderPullCandidateId != 0)
            {
                StopFateOwnedNavigation();
                _experimentalGrinderMacroAnchorId = 0;
                ClearExperimentalGrinderMacroTargetCandidate();
                _fateContext.AutomationStatus =
                    $"暂缓拉怪（{_experimentalGrinderPullHoldReason}）。RSR 保持运行，BMR 和 vnav 暂不跟随目标。";
                return true;
            }
        }

        var macroNavigationActive = _fateContext.NavigationActive
            && _fateContext.NavigationIntent == FateNavigationIntent.CombatTarget;
        if (macroNavigationActive
            && _experimentalGrinderMacroAnchorId != 0
            && _experimentalGrinderMacroAnchorId != target.GameObjectId)
        {
            if (IsLoadedExperimentalGrinderFateEnemy(_experimentalGrinderMacroAnchorId, fate.FateId))
            {
                if (!IsExperimentalGrinderMacroTargetStable(target.GameObjectId, now, out var remainingMs))
                {
                    _fateContext.AutomationStatus =
                        $"RSR 已切换至{target.Name.TextValue}，保持当前 vnav 目标点 {remainingMs:F0} 毫秒后再规划路线。";
                    return true;
                }

                _experimentalGrinderMacroAnchorId = 0;
            }
            else
            {
                StopFateOwnedNavigation();
                _experimentalGrinderMacroAnchorId = 0;
                ClearExperimentalGrinderMacroTargetCandidate();
            }
        }

        if (horizontalDistance > macroHandoffDistance)
        {
            if (!(macroNavigationActive && _experimentalGrinderMacroAnchorId == target.GameObjectId)
                && !IsExperimentalGrinderMacroTargetStable(target.GameObjectId, now, out var remainingMs))
            {
                var waitTelemetryAvailable = BossModIPC.TryGetNavigationState(out _);
                if (waitTelemetryAvailable)
                    _ = _fateTacticalMovement.Acquire(player.ClassJob.RowId, false);

                _fateContext.AutomationStatus =
                    $"RSR 已选择 {horizontalDistance:F1} 米外的{target.Name.TextValue}，等待 {remainingMs:F0} 毫秒后由 vnav 接近。";
                return true;
            }

            ClearExperimentalGrinderMacroTargetCandidate();
            ReleaseFateTacticalMovement();
            EnsureFateNavigation(target.Position, false, $"实验性连刷目标（{target.GameObjectId}）", FateNavigationIntent.CombatTarget);
            _experimentalGrinderMacroAnchorId = target.GameObjectId;
            _fateContext.AutomationStatus = $"vnav 正在接近{target.Name.TextValue}（{horizontalDistance:F1} 米），RSR AutoDuty 可继续攻击或切换目标。";
            return true;
        }

        StopFateOwnedNavigation();
        _experimentalGrinderMacroAnchorId = 0;

        if (TryStartExperimentalGrinderMultiPull(fate, enemies, target, combatPolicy, player, true, out var multiPullStatus))
        {
            _fateContext.AutomationStatus = multiPullStatus;
            return true;
        }

        var bossModTelemetryAvailable = BossModIPC.TryGetNavigationState(out _);
        if (bossModTelemetryAvailable && _fateTacticalMovement.Acquire(player.ClassJob.RowId, false))
        {
            ClearExperimentalGrinderMacroTargetCandidate();
            _fateTerrainRecovery.Tick(_fateTacticalMovement, target.GameObjectId, player.Position);
            if (_fateTerrainRecovery.IsRecovering)
            {
                _fateContext.AutomationStatus = $"{_fateTerrainRecovery.Status} 调整位置时 RSR 继续运行。";
                return true;
            }

            var moving = BossModIPC.TryGetNavigationState(out var navigationState) && navigationState.MovementActive;
            _fateContext.AutomationStatus = $"RSR AutoDuty（{targetingType}）持续运行，BossMod 正在跟随{target.Name.TextValue}（{horizontalDistance:F1} 米，BMR 移动中 {moving}）。";
            return true;
        }

        ReleaseFateTacticalMovement();
        var distance = Vector3.Distance(player.Position, target.Position);
        if (distance > FateCombatEngageDistance)
        {
            if (!IsExperimentalGrinderMacroTargetStable(target.GameObjectId, now, out var remainingMs))
            {
                _fateContext.AutomationStatus =
                    $"BossMod 不可用，等待 RSR 目标稳定 {remainingMs:F0} 毫秒后切换到 vnav。";
                return true;
            }

            ClearExperimentalGrinderMacroTargetCandidate();
            EnsureFateNavigation(target.Position, false, $"vnav 备用目标（{target.GameObjectId}）", FateNavigationIntent.CombatTarget);
            _experimentalGrinderMacroAnchorId = target.GameObjectId;
            _fateContext.AutomationStatus = $"BossMod 走位不可用，由 vnav 接近{target.Name.TextValue}（{distance:F1} 米），RSR 继续运行。";
        }
        else
        {
            ClearExperimentalGrinderMacroTargetCandidate();
            StopFateOwnedNavigation();
            _experimentalGrinderMacroAnchorId = 0;
            _fateContext.AutomationStatus = $"BossMod 走位不可用，由 RSR 攻击{target.Name.TextValue}，不强制移动。";
        }

        return true;
    }

    private bool TryStartExperimentalGrinderMultiPull(
        IFate fate,
        IReadOnlyList<IBattleNpc> enemies,
        IBattleNpc currentTarget,
        ExperimentalGrinderCombatPolicy combatPolicy,
        IPlayerCharacter player,
        bool countCurrentTargetAsEngaged,
        out string status)
    {
        status = string.Empty;
        var config = Service.Configuration.FateGrinder;
        if (!config.MultiPullEnabled || combatPolicy != ExperimentalGrinderCombatPolicy.GenericPack)
        {
            ClearExperimentalGrinderPullCandidate();
            ClearExperimentalGrinderPullHold();
            return false;
        }

        var classJobId = player.ClassJob.RowId;
        var jobAbbreviation = FateGrinderMultiPullProfiles.GetAbbreviation(classJobId);
        var configuredPackSize = FateGrinderMultiPullProfiles.GetPackSize(config, classJobId);
        if (configuredPackSize <= 1)
        {
            ClearExperimentalGrinderPullCandidate();
            SetExperimentalGrinderPullHold($"{jobAbbreviation}已设为单目标");
            return false;
        }

        var actualThreatIds = FateTargeting.GetCurrentFateThreatIds(fate.FateId);
        if (actualThreatIds.Count == 0 && _experimentalGrinderPullCandidateId == 0)
        {
            _experimentalGrinderPackAnchor = null;
            SetExperimentalGrinderPullHold("等待首个任务敌人进入战斗后再继续拉怪");
            return false;
        }

        var desiredPackSize = _experimentalGrinderAdaptivePackCeiling > 0
            ? Math.Min(configuredPackSize, _experimentalGrinderAdaptivePackCeiling)
            : configuredPackSize;
        var pendingCandidate = FindLoadedExperimentalGrinderFateEnemy(_experimentalGrinderPullCandidateId, fate.FateId);
        var candidateActuallyEngaged = pendingCandidate != null && actualThreatIds.Contains(pendingCandidate.GameObjectId);

        var engagedIds = new HashSet<ulong>(actualThreatIds);
        if (countCurrentTargetAsEngaged
            && (_experimentalGrinderPullCandidateId == 0 || currentTarget.GameObjectId != _experimentalGrinderPullCandidateId || candidateActuallyEngaged))
            engagedIds.Add(currentTarget.GameObjectId);
        var engagedCount = engagedIds.Count;
        var now = DateTime.Now;

        if (_experimentalGrinderPullCandidateId != 0
            && TryDetectExperimentalGrinderProtectedPressureLoss(fate.FateId, actualThreatIds, now, out var lostThreatId, out var lostThreatName))
        {
            var candidateId = _experimentalGrinderPullCandidateId;
            var candidateName = pendingCandidate?.Name.TextValue ?? candidateId.ToString();
            if (_fateContext.NavigationActive && _fateContext.NavigationIntent == FateNavigationIntent.PullCandidate)
                StopFateOwnedNavigation();

            var retainedCount = Math.Max(2, actualThreatIds.Count);
            var previousCeiling = _experimentalGrinderAdaptivePackCeiling > 0
                ? _experimentalGrinderAdaptivePackCeiling
                : configuredPackSize;
            _experimentalGrinderAdaptivePackCeiling = Math.Min(previousCeiling, retainedCount);
            _experimentalGrinderRetentionHoldUntil = now.AddMilliseconds(GrinderMultiPullRetentionRecoveryMs);
            RestoreExperimentalGrinderRetainedPackTarget(
                fate.FateId,
                actualThreatIds,
                candidateId,
                "拉怪导致原有敌人脱战");
            SuppressExperimentalGrinderPullCandidate(candidateId, now);
            ClearExperimentalGrinderPullCandidate();
            SetExperimentalGrinderPullHold(
                $"{lostThreatName}已脱战，拉怪上限调整为 {_experimentalGrinderAdaptivePackCeiling}/{configuredPackSize}");
            Service.PluginLog.Verbose($"[ZodiacBuddy/GRINDER-PULL] Aborted '{candidateName}' ({candidateId}); lost pressure on '{lostThreatName}' ({lostThreatId}), pack ceiling={_experimentalGrinderAdaptivePackCeiling}/{configuredPackSize}.");
            return false;
        }

        if (candidateActuallyEngaged)
        {
            var acquiredName = pendingCandidate!.Name.TextValue;
            var acquiredId = pendingCandidate.GameObjectId;
            if (_fateContext.NavigationActive && _fateContext.NavigationIntent == FateNavigationIntent.PullCandidate)
                StopFateOwnedNavigation();
            ClearExperimentalGrinderPullCandidate();
            _experimentalGrinderNextPullAt = DateTime.Now.AddMilliseconds(600);
            ClearExperimentalGrinderPullHold();
            Service.PluginLog.Verbose($"[ZodiacBuddy/GRINDER-PULL] Acquired '{acquiredName}' ({acquiredId}), pack={actualThreatIds.Count}/{desiredPackSize}.");
            return false;
        }

        if (engagedCount >= desiredPackSize)
        {
            ClearExperimentalGrinderPullCandidate();
            SetExperimentalGrinderPullHold($"拉怪数量已满 {engagedCount}/{desiredPackSize}{(desiredPackSize != configuredPackSize ? $"（设定为 {configuredPackSize}，因丢失仇恨已下调上限）" : string.Empty)}");
            return false;
        }

        if (player.MaxHp == 0)
        {
            ClearExperimentalGrinderPullCandidate();
            SetExperimentalGrinderPullHold("无法读取角色生命值");
            return false;
        }

        var hpPercent = (int)MathF.Round(player.CurrentHp * 100f / player.MaxHp);
        if (hpPercent < config.EffectiveMultiPullHpFloorPercent)
        {
            ClearExperimentalGrinderPullCandidate();
            SetExperimentalGrinderPullHold($"生命值 {hpPercent}% 低于 {config.EffectiveMultiPullHpFloorPercent}%");
            return false;
        }

        if (fate.Progress >= GrinderMultiPullStopProgressPercent)
        {
            ClearExperimentalGrinderPullCandidate();
            SetExperimentalGrinderPullHold($"危命任务进度为 {fate.Progress}%");
            return false;
        }

        if (HasNearbyForlorn(enemies, player.Position))
        {
            ClearExperimentalGrinderPullCandidate();
            SetExperimentalGrinderPullHold("附近有迷失者或迷失少女");
            return false;
        }

        _ = FateTargeting.GetBestDirectThreatTarget(
            fate.FateId,
            0,
            fate.Position,
            fate.Radius,
            true,
            out var externalThreats,
            out _,
            out _,
            out _);
        if (externalThreats > 0)
        {
            ClearExperimentalGrinderPullCandidate();
            SetExperimentalGrinderPullHold($"任务外敌人数量 {externalThreats}");
            return false;
        }

        var pullRadius = config.EffectiveMultiPullRadius;
        var pullRadiusSquared = pullRadius * pullRadius;
        if (now < _experimentalGrinderRetentionHoldUntil)
        {
            var remainingMs = (_experimentalGrinderRetentionHoldUntil - now).TotalMilliseconds;
            SetExperimentalGrinderPullHold($"丢失仇恨后正在重新聚怪（{remainingMs:F0} 毫秒）");
            return false;
        }

        var maxPackSpread = pullRadius + 4f;
        var maxPackSpreadSquared = maxPackSpread * maxPackSpread;
        foreach (var enemy in enemies)
        {
            if (engagedIds.Contains(enemy.GameObjectId)
                && NavigationGeometry.HorizontalDistanceSquared(player.Position, enemy.Position) > maxPackSpreadSquared)
            {
                ClearExperimentalGrinderPullCandidate();
                SetExperimentalGrinderPullHold($"当前怪群间距已超过 {maxPackSpread:F0} 米");
                return false;
            }
        }

        if (_experimentalGrinderPullCandidateId != 0)
        {
            if (pendingCandidate == null)
            {
                var lostId = _experimentalGrinderPullCandidateId;
                ClearExperimentalGrinderPullCandidate();
                _experimentalGrinderNextPullAt = now.AddMilliseconds(600);
                SetExperimentalGrinderPullHold($"拉怪目标 {lostId} 已消失");
                return false;
            }

            if (!IsExperimentalGrinderCandidateInsideRetentionEnvelope(
                    pendingCandidate,
                    enemies,
                    engagedIds,
                    pullRadius,
                    maxPackSpread,
                    out var retentionReason))
            {
                var abandonedId = pendingCandidate.GameObjectId;
                var abandonedName = pendingCandidate.Name.TextValue;
                RestoreExperimentalGrinderRetainedPackTarget(
                    fate.FateId,
                    actualThreatIds,
                    abandonedId,
                    retentionReason);
                SuppressExperimentalGrinderPullCandidate(abandonedId, now);
                ClearExperimentalGrinderPullCandidate();
                _experimentalGrinderNextPullAt = now.AddMilliseconds(600);
                SetExperimentalGrinderPullHold(retentionReason);
                Service.PluginLog.Verbose($"[ZodiacBuddy/GRINDER-PULL] Abandoned '{abandonedName}' ({abandonedId}): {retentionReason}.");
                return false;
            }

            var candidateDistanceSquared = NavigationGeometry.HorizontalDistanceSquared(player.Position, pendingCandidate.Position);
            if (candidateDistanceSquared > pullRadiusSquared)
            {
                var abandonedId = pendingCandidate.GameObjectId;
                var abandonedName = pendingCandidate.Name.TextValue;
                SuppressExperimentalGrinderPullCandidate(abandonedId, now);
                ClearExperimentalGrinderPullCandidate();
                SetExperimentalGrinderPullHold($"目标{abandonedName}已离开 {pullRadius:F0} 米范围");
                return false;
            }

            if (_experimentalGrinderPullCandidateSince != DateTime.MinValue
                && (now - _experimentalGrinderPullCandidateSince).TotalMilliseconds >= GrinderMultiPullCandidateTimeoutMs)
            {
                var timedOutId = pendingCandidate.GameObjectId;
                var timedOutName = pendingCandidate.Name.TextValue;
                SuppressExperimentalGrinderPullCandidate(timedOutId, now);
                ClearExperimentalGrinderPullCandidate();
                _experimentalGrinderNextPullAt = now.AddMilliseconds(600);
                SetExperimentalGrinderPullHold($"目标{timedOutName}在 {GrinderMultiPullCandidateTimeoutMs / 1000d:F0} 秒内未进入战斗");
                Service.PluginLog.Verbose($"[ZodiacBuddy/GRINDER-PULL] Timed out '{timedOutName}' ({timedOutId}); suppressed for {GrinderMultiPullRetrySuppressMs / 1000d:F0}s.");
                return false;
            }

            if (_fateContext.NavigationActive && _fateContext.NavigationIntent == FateNavigationIntent.PullCandidate)
            {
                status =
                    $"{jobAbbreviation}拉怪进度 {engagedCount}/{desiredPackSize}，正在拉取{pendingCandidate.Name.TextValue}，RSR 可自由切换目标并攻击。";
                return true;
            }

            if (_experimentalGrinderPullProbeUntil != DateTime.MinValue)
            {
                if (now < _experimentalGrinderPullProbeUntil)
                {
                    var remainingMs = (_experimentalGrinderPullProbeUntil - now).TotalMilliseconds;
                    ClearExperimentalGrinderPullHold();
                    status =
                        $"已靠近{pendingCandidate.Name.TextValue}，等待 {remainingMs:F0} 毫秒确认进入战斗。RSR 保持运行，暂不移动。";
                    return true;
                }

                var failedId = pendingCandidate.GameObjectId;
                var failedName = pendingCandidate.Name.TextValue;
                SuppressExperimentalGrinderPullCandidate(failedId, now);
                ClearExperimentalGrinderPullCandidate();
                _experimentalGrinderNextPullAt = now.AddMilliseconds(600);
                SetExperimentalGrinderPullHold($"靠近{failedName}后仍未进入战斗");
                Service.PluginLog.Verbose($"[ZodiacBuddy/GRINDER-PULL] Probe missed '{failedName}' ({failedId}); suppressed for {GrinderMultiPullRetrySuppressMs / 1000d:F0}s.");
                return false;
            }

            if (now < _experimentalGrinderNextPullAt)
            {
                SetExperimentalGrinderPullHold($"已锁定{pendingCandidate.Name.TextValue}，等待重新规划短程路线");
                return false;
            }

            ClearExperimentalGrinderPullHold();
            return StartExperimentalGrinderPullNudge(
                pendingCandidate,
                currentTarget,
                player,
                jobAbbreviation,
                engagedCount,
                desiredPackSize,
                pullRadius,
                now,
                out status,
                continuingCandidate: true);
        }

        if (now < _experimentalGrinderNextPullAt)
        {
            SetExperimentalGrinderPullHold($"正在聚怪 {engagedCount}/{desiredPackSize}");
            return false;
        }

        IBattleNpc? candidate = null;
        var bestDistanceSquared = float.MaxValue;
        string? nearestRetentionRejection = null;
        var nearestRejectedDistanceSquared = float.MaxValue;
        foreach (var enemy in enemies)
        {
            if (engagedIds.Contains(enemy.GameObjectId)
                || IsForlorn(enemy)
                || IsExperimentalGrinderPullCandidateSuppressed(enemy.GameObjectId, now))
                continue;

            var distanceSquared = NavigationGeometry.HorizontalDistanceSquared(player.Position, enemy.Position);
            if (distanceSquared > pullRadiusSquared)
                continue;

            if (!IsExperimentalGrinderCandidateInsideRetentionEnvelope(
                    enemy,
                    enemies,
                    engagedIds,
                    pullRadius,
                    maxPackSpread,
                    out var retentionReason))
            {
                if (distanceSquared < nearestRejectedDistanceSquared)
                {
                    nearestRejectedDistanceSquared = distanceSquared;
                    nearestRetentionRejection = retentionReason;
                }
                continue;
            }

            if (distanceSquared >= bestDistanceSquared)
                continue;

            candidate = enemy;
            bestDistanceSquared = distanceSquared;
        }

        if (candidate == null)
        {
            SetExperimentalGrinderPullHold(nearestRetentionRejection ?? $"{pullRadius:F0} 米内没有尚未参战的任务敌人");
            return false;
        }

        _experimentalGrinderPullProtectedThreatIds.Clear();
        foreach (var threatId in actualThreatIds)
            _experimentalGrinderPullProtectedThreatIds.Add(threatId);
        _experimentalGrinderPullPressureLossSince = DateTime.MinValue;
        _experimentalGrinderPullPressureLostId = 0;
        _experimentalGrinderPullCandidateId = candidate.GameObjectId;
        _experimentalGrinderPullCandidateSince = now;
        _experimentalGrinderNextPullAt = DateTime.MinValue;
        ClearExperimentalGrinderPullHold();
        return StartExperimentalGrinderPullNudge(
            candidate,
            currentTarget,
            player,
            jobAbbreviation,
            engagedCount,
            desiredPackSize,
            pullRadius,
            now,
            out status,
            continuingCandidate: false);
    }

    private bool StartExperimentalGrinderPullNudge(
        IBattleNpc candidate,
        IBattleNpc currentTarget,
        IPlayerCharacter player,
        string jobAbbreviation,
        int engagedCount,
        int desiredPackSize,
        float pullRadius,
        DateTime now,
        out string status,
        bool continuingCandidate)
    {
        status = string.Empty;
        var candidateDistance = MathF.Sqrt(NavigationGeometry.HorizontalDistanceSquared(player.Position, candidate.Position));
        var arrivalDistance = GetExperimentalGrinderPullArrivalDistance(candidate);
        ClearExperimentalGrinderMacroTargetCandidate();
        EnsureFateNavigation(
            candidate.Position,
            false,
            $"拉怪目标（{candidate.GameObjectId}）",
            FateNavigationIntent.PullCandidate,
            arrivalDistance);
        if (!_fateContext.NavigationActive || _fateContext.NavigationIntent != FateNavigationIntent.PullCandidate)
        {
            _experimentalGrinderNextPullAt = now.AddMilliseconds(600);
            SetExperimentalGrinderPullHold("无法使用短程拉怪导航");
            return false;
        }

        if (!continuingCandidate)
            Service.PluginLog.Verbose($"[ZodiacBuddy/GRINDER-PULL] Pulling '{candidate.Name.TextValue}' ({candidate.GameObjectId}), pack={engagedCount}/{desiredPackSize}, distance={candidateDistance:F1}y.");
        status =
            $"{jobAbbreviation}拉怪进度 {engagedCount}/{desiredPackSize}，" +
            $"正在接近{candidate.Name.TextValue}（{candidateDistance:F1} 米），由 RSR 选敌和攻击。";
        return true;
    }

    private static float GetExperimentalGrinderPullArrivalDistance(IBattleNpc candidate)
    {
        return Math.Clamp(candidate.HitboxRadius + 0.75f, 2.25f, 4f);
    }

    private void ClearExperimentalGrinderPullCandidate()
    {
        _experimentalGrinderPullCandidateId = 0;
        _experimentalGrinderPullCandidateSince = DateTime.MinValue;
        _experimentalGrinderPullProbeUntil = DateTime.MinValue;
        _experimentalGrinderPullProtectedThreatIds.Clear();
        _experimentalGrinderPullPressureLossSince = DateTime.MinValue;
        _experimentalGrinderPullPressureLostId = 0;
    }

    private void ResetExperimentalGrinderRetentionForNewRun()
    {
        _experimentalGrinderPackAnchor = null;
        _experimentalGrinderPullProtectedThreatIds.Clear();
        _experimentalGrinderPullPressureLossSince = DateTime.MinValue;
        _experimentalGrinderPullPressureLostId = 0;
        _experimentalGrinderRetentionHoldUntil = DateTime.MinValue;
        _experimentalGrinderAdaptivePackCeiling = 0;
    }

    private bool TryDetectExperimentalGrinderProtectedPressureLoss(
        ushort fateId,
        HashSet<ulong> actualThreatIds,
        DateTime now,
        out ulong lostThreatId,
        out string lostThreatName)
    {
        lostThreatId = 0;
        lostThreatName = string.Empty;
        if (_experimentalGrinderPullProtectedThreatIds.Count == 0)
        {
            _experimentalGrinderPullPressureLossSince = DateTime.MinValue;
            _experimentalGrinderPullPressureLostId = 0;
            return false;
        }

        ulong missingId = 0;
        string missingName = string.Empty;
        foreach (var protectedId in _experimentalGrinderPullProtectedThreatIds.ToArray())
        {
            if (actualThreatIds.Contains(protectedId))
                continue;

            var stillAlive = FindLoadedExperimentalGrinderFateEnemy(protectedId, fateId);
            if (stillAlive == null)
            {
                _experimentalGrinderPullProtectedThreatIds.Remove(protectedId);
                continue;
            }

            missingId = protectedId;
            missingName = stillAlive.Name.TextValue;
            break;
        }

        if (missingId == 0)
        {
            _experimentalGrinderPullPressureLossSince = DateTime.MinValue;
            _experimentalGrinderPullPressureLostId = 0;
            return false;
        }

        if (_experimentalGrinderPullPressureLostId != missingId)
        {
            _experimentalGrinderPullPressureLostId = missingId;
            _experimentalGrinderPullPressureLossSince = now;
            return false;
        }

        if (_experimentalGrinderPullPressureLossSince == DateTime.MinValue)
            _experimentalGrinderPullPressureLossSince = now;

        if ((now - _experimentalGrinderPullPressureLossSince).TotalMilliseconds < GrinderMultiPullPressureLossDebounceMs)
            return false;

        lostThreatId = missingId;
        lostThreatName = missingName;
        return true;
    }

    private void RefreshExperimentalGrinderPackAnchor(
        IFate fate,
        ExperimentalGrinderCombatPolicy combatPolicy,
        IPlayerCharacter player,
        HashSet<ulong> actualThreatIds)
    {
        var config = Service.Configuration.FateGrinder;
        if (!config.MultiPullEnabled || combatPolicy != ExperimentalGrinderCombatPolicy.GenericPack)
        {
            _experimentalGrinderPackAnchor = null;
            return;
        }

        if (actualThreatIds.Count == 0)
        {
            if (_experimentalGrinderPullCandidateId == 0 && _experimentalGrinderPackAnchor != null)
            {
                _experimentalGrinderPackAnchor = null;
                _experimentalGrinderRetentionHoldUntil = DateTime.MinValue;
            }

            return;
        }

        if (_experimentalGrinderPackAnchor != null)
            return;

        _experimentalGrinderPackAnchor = player.Position;
    }

    private string BuildExperimentalGrinderRsrRetentionReason(
        IBattleNpc target,
        IReadOnlyList<IBattleNpc> enemies,
        HashSet<ulong> actualThreatIds,
        float pullRadius)
    {
        if (!IsExperimentalGrinderCandidateInsideRetentionEnvelope(
                target,
                enemies,
                actualThreatIds,
                pullRadius,
                pullRadius + 4f,
                out var envelopeReason))
            return envelopeReason;

        return "RSR 选中了尚未参战的敌人，已有怪群时仅由拉怪功能接近新目标";
    }

    private bool IsExperimentalGrinderCandidateInsideRetentionEnvelope(
        IBattleNpc candidate,
        IReadOnlyList<IBattleNpc> enemies,
        HashSet<ulong> engagedIds,
        float pullRadius,
        float maxPackSpread,
        out string reason)
    {
        reason = string.Empty;
        if (_experimentalGrinderPackAnchor is Vector3 packAnchor
            && NavigationGeometry.HorizontalDistanceSquared(packAnchor, candidate.Position) > pullRadius * pullRadius)
        {
            reason = $"接近{candidate.Name.TextValue}会离开聚怪点 {pullRadius:F0} 米以上";
            return false;
        }

        var maxPackSpreadSquared = maxPackSpread * maxPackSpread;
        foreach (var enemy in enemies)
        {
            if (!engagedIds.Contains(enemy.GameObjectId) || enemy.GameObjectId == candidate.GameObjectId)
                continue;

            if (NavigationGeometry.HorizontalDistanceSquared(enemy.Position, candidate.Position) <= maxPackSpreadSquared)
                continue;

            reason = $"接近{candidate.Name.TextValue}会使其与{enemy.Name.TextValue}的间距超过 {maxPackSpread:F0} 米";
            return false;
        }

        return true;
    }

    private IBattleNpc? RestoreExperimentalGrinderRetainedPackTarget(
        ushort fateId,
        HashSet<ulong> actualThreatIds,
        ulong rejectedCandidateId,
        string reason)
    {
        if (actualThreatIds.Count == 0)
            return null;

        if (Svc.Targets.Target is IBattleNpc existing && actualThreatIds.Contains(existing.GameObjectId))
            return existing;

        var player = Player.Object;
        IBattleNpc? retainedTarget = null;
        var bestDistanceSquared = float.MaxValue;
        foreach (var threatId in actualThreatIds)
        {
            var threat = FindLoadedExperimentalGrinderFateEnemy(threatId, fateId);
            if (threat == null)
                continue;

            var distanceSquared = player == null
                ? 0f
                : NavigationGeometry.HorizontalDistanceSquared(player.Position, threat.Position);
            if (retainedTarget != null && distanceSquared >= bestDistanceSquared)
                continue;

            retainedTarget = threat;
            bestDistanceSquared = distanceSquared;
        }

        if (retainedTarget == null)
            return null;

        Svc.Targets.Target = retainedTarget;
        _experimentalGrinderRsrTargetMissingSince = DateTime.MinValue;
        _experimentalGrinderMacroAnchorId = 0;
        ClearExperimentalGrinderMacroTargetCandidate();
        return retainedTarget;
    }

    private void SuppressExperimentalGrinderPullCandidate(ulong candidateId, DateTime now)
    {
        _experimentalGrinderSuppressedPullCandidateId = candidateId;
        _experimentalGrinderSuppressedPullCandidateUntil = now.AddMilliseconds(GrinderMultiPullRetrySuppressMs);
    }

    private bool IsExperimentalGrinderPullCandidateSuppressed(ulong candidateId, DateTime now)
    {
        if (_experimentalGrinderSuppressedPullCandidateId == 0)
            return false;

        if (now >= _experimentalGrinderSuppressedPullCandidateUntil)
        {
            _experimentalGrinderSuppressedPullCandidateId = 0;
            _experimentalGrinderSuppressedPullCandidateUntil = DateTime.MinValue;
            return false;
        }

        return _experimentalGrinderSuppressedPullCandidateId == candidateId;
    }

    private void SetExperimentalGrinderPullHold(string reason)
    {
        if (string.Equals(_experimentalGrinderPullHoldReason, reason, StringComparison.Ordinal))
            return;

        _experimentalGrinderPullHoldReason = reason;
    }

    private void ClearExperimentalGrinderPullHold()
        => _experimentalGrinderPullHoldReason = string.Empty;

    private static bool HasNearbyForlorn(IReadOnlyList<IBattleNpc> enemies, Vector3 playerPosition)
    {
        var radiusSquared = GrinderForlornPriorityRadius * GrinderForlornPriorityRadius;
        foreach (var enemy in enemies)
        {
            if (IsForlorn(enemy)
                && NavigationGeometry.HorizontalDistanceSquared(playerPosition, enemy.Position) <= radiusSquared)
                return true;
        }

        return false;
    }

    private static bool IsForlorn(IBattleNpc enemy)
        => enemy.NameId is ForlornNameId or ForlornMaidenNameId;

    private bool IsExperimentalGrinderMacroTargetStable(ulong targetId, DateTime now, out double remainingMs)
    {
        if (_experimentalGrinderPendingMacroTargetId != targetId)
        {
            _experimentalGrinderPendingMacroTargetId = targetId;
            _experimentalGrinderPendingMacroTargetSince = now;
            remainingMs = GrinderMacroTargetCommitMs;
            return false;
        }

        var elapsedMs = (now - _experimentalGrinderPendingMacroTargetSince).TotalMilliseconds;
        remainingMs = Math.Max(0d, GrinderMacroTargetCommitMs - elapsedMs);
        return elapsedMs >= GrinderMacroTargetCommitMs;
    }

    private void ClearExperimentalGrinderMacroTargetCandidate()
    {
        _experimentalGrinderPendingMacroTargetId = 0;
        _experimentalGrinderPendingMacroTargetSince = DateTime.MinValue;
    }

    private static bool IsLoadedExperimentalGrinderFateEnemy(ulong gameObjectId, ushort fateId)
        => FindLoadedExperimentalGrinderFateEnemy(gameObjectId, fateId) != null;

    private static IBattleNpc? FindLoadedExperimentalGrinderFateEnemy(ulong gameObjectId, ushort fateId)
    {
        if (gameObjectId == 0 || fateId == 0)
            return null;

        foreach (var obj in Svc.Objects)
        {
            if (obj.GameObjectId == gameObjectId
                && obj is IBattleNpc npc
                && FateTargeting.IsFateEnemy(npc, fateId))
                return npc;
        }

        return null;
    }

    private bool IsExperimentalGrinderCombatEligibleFate(IFate fate)
        => _fateContext.Request.Purpose == FateExecutionPurpose.GeneralGrinder
            && Service.Configuration.FateGrinder.ExperimentalCombat
            && !IsDefendFate(fate.FateId)
            && !IsEscortFate(fate.FateId)
            && !IsCollectFate(fate.FateId)
            && !FateMetadata.PrefersEventObjects(fate.FateId)
            && FateMetadata.GetPrimaryCombatTargetName(fate.FateId) == null
            && FateMetadata.GetSecondaryCombatTargetName(fate.FateId) == null
            && FateMetadata.GetFallbackSpawnerName(fate.FateId) == null;

    private bool DriveExperimentalGrinderNoObjectiveTargets(IFate fate)
    {
        if (_experimentalGrinderTargetFreelyActive || _fateRotationSolver.IsAutoDutyOwned)
            ReleaseExperimentalGrinderCombatSession("当前危命任务的敌人尚未出现", true);

        var fallbackThreat = _fateCombatTargets.SelectFallbackDirectThreat(fate.FateId, fate.Position, fate.Radius);
        if (fallbackThreat != null)
        {
            DriveFateEnemy(fate, fallbackThreat);
            return true;
        }

        _fateContext.CombatTargetId = 0;
        _fateCombatEngagement.Reset();
        ReleaseFateTacticalMovement();

        if (_fateContext.NoCombatTargetSince == DateTime.MinValue)
        {
            _fateContext.NoCombatTargetSince = DateTime.Now;
            StopFateOwnedNavigation();
            _fateContext.AutomationStatus = $"正在等待“{FateMetadata.GetName(fate.FateId)}”的下一波敌人，暂时停用 RSR AutoDuty 的自由选敌。";
            return true;
        }

        if ((DateTime.Now - _fateContext.NoCombatTargetSince).TotalMilliseconds < FateCombatReacquireDelayMs)
        {
            StopFateOwnedNavigation();
            _fateContext.AutomationStatus = $"正在等待“{FateMetadata.GetName(fate.FateId)}”的下一波敌人，发现任务敌人前保持暂停 RSR。";
            return true;
        }

        var centerDestination = ResolveReachableFateDestination(fate.Position, Math.Min(12f, Math.Max(6f, fate.Radius * 0.25f)), fate.Position.Y) ?? fate.Position;
        var centerDistanceSquared = NavigationGeometry.HorizontalDistanceSquared(Player.Object!.Position, centerDestination);
        if (centerDistanceSquared > FateCombatReacquireCenterTolerance * FateCombatReacquireCenterTolerance)
        {
            EnsureFateNavigation(centerDestination, false, $"危命任务中心（{fate.FateId}）", FateNavigationIntent.ReacquireCenter);
            _fateContext.AutomationStatus = $"“{FateMetadata.GetName(fate.FateId)}”中未发现敌人，正在前往任务中心。已暂停 RSR，避免误选无关目标。";
            return true;
        }

        StopFateOwnedNavigation();
        _fateContext.AutomationStatus = $"已到达“{FateMetadata.GetName(fate.FateId)}”中心附近，暂停 RSR 并等待下一波敌人。";
        return true;
    }

    private static List<IBattleNpc> GetLoadedGrinderFateEnemies(ushort fateId)
    {
        var enemies = new List<IBattleNpc>();
        foreach (var obj in Svc.Objects)
        {
            if (obj is IBattleNpc npc && FateTargeting.IsFateEnemy(npc, fateId))
                enemies.Add(npc);
        }
        return enemies;
    }

    private static IBattleNpc? GetCurrentExperimentalGrinderTarget(ushort fateId)
        => Svc.Targets.Target is IBattleNpc current && FateTargeting.IsFateEnemy(current, fateId)
            ? current
            : null;

    private static IBattleNpc? SelectExperimentalGrinderSeedTarget(IReadOnlyList<IBattleNpc> enemies, ExperimentalGrinderCombatPolicy policy)
    {
        var player = Player.Object;
        if (player == null || enemies.Count == 0)
            return null;

        IBattleNpc? best = null;
        var bestDistance = float.MaxValue;
        uint bestMaxHp = 0;
        foreach (var enemy in enemies)
        {
            var distance = Vector3.DistanceSquared(player.Position, enemy.Position);
            if (policy == ExperimentalGrinderCombatPolicy.Boss)
            {
                if (best == null || enemy.MaxHp > bestMaxHp || (enemy.MaxHp == bestMaxHp && distance < bestDistance))
                {
                    best = enemy;
                    bestMaxHp = enemy.MaxHp;
                    bestDistance = distance;
                }
            }
            else if (best == null || distance < bestDistance)
            {
                best = enemy;
                bestDistance = distance;
            }
        }

        return best;
    }

    private static ExperimentalGrinderCombatPolicy ClassifyExperimentalGrinderCombat(IReadOnlyList<IBattleNpc> enemies)
    {
        if (enemies.Count <= 1)
            return ExperimentalGrinderCombatPolicy.Boss;

        uint highest = 0;
        uint second = 0;
        foreach (var enemy in enemies)
        {
            var hp = enemy.MaxHp;
            if (hp > highest)
            {
                second = highest;
                highest = hp;
            }
            else if (hp > second)
            {
                second = hp;
            }
        }

        if (second == 0 || highest >= second * GrinderBossMaxHpRatio)
            return ExperimentalGrinderCombatPolicy.Boss;

        return ExperimentalGrinderCombatPolicy.GenericPack;
    }

    private enum ExperimentalGrinderCombatPolicy
    {
        GenericPack,
        Boss,
    }
}
