    using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace ZodiacBuddy.Systems.Fates;

internal enum FateEgressOutcome
{
    Running,
    Safe,
    Failed,
}

internal sealed class FatePreemptionEgressController
{
    private const double PathfindTimeoutSeconds = 6d;
    private const double MovementProgressTimeoutSeconds = 6d;
    private const double StopRetrySeconds = 1d;
    private const float SafeOutsideMargin = 10f;
    private const float PathTargetMargin = 20f;
    private const float ExtensionDistance = 20f;
    private const float ArrivalDistance = 2.5f;
    private const float ProgressDistance = 1f;
    private const float SuccessfulSegmentDistance = 4f;
    private const float ProjectionVerticalTolerance = 12f;
    private const int MaxCandidateAttempts = 12;

    private static readonly float[] CandidateAngles =
    [
        0f,
        MathF.PI / 4f,
        -MathF.PI / 4f,
        MathF.PI / 2f,
        -MathF.PI / 2f,
        3f * MathF.PI / 4f,
        -3f * MathF.PI / 4f,
    ];

    private EgressState state;
    private StopDisposition stopDisposition;
    private Vector3 fateCenter;
    private float fateRadius;
    private int candidateAttempt;
    private Vector3 destination;
    private Vector3 segmentStart;
    private Vector3 progressAnchor;
    private DateTime stateDeadline;
    private DateTime progressDeadline;
    private DateTime movementStartedAt;
    private bool pathStarted;
    private bool pathOwned;
    private CancellationTokenSource? pathCancellation;
    private Task<List<Vector3>>? pathTask;
    private string stopReason = string.Empty;

    internal bool IsActive { get; private set; }
    internal string Status { get; private set; } = string.Empty;

    internal void Begin(Vector3 center, float radius)
    {
        Reset();
        fateCenter = center;
        fateRadius = Math.Max(1f, radius);
        IsActive = true;
        state = EgressState.Idle;
        Status = "正在根据地形规划撤离路线。";
    }

    internal FateEgressOutcome Tick(Vector3 playerPosition, bool inCombat)
    {
        if (!IsActive)
            return FateEgressOutcome.Failed;

        if (state == EgressState.Pathfinding && IsSafe(playerPosition, inCombat))
        {
            BeginStop(StopDisposition.Safe, "寻路期间已离开任务区域并脱战", DateTime.Now);
            return FateEgressOutcome.Running;
        }

        switch (state)
        {
            case EgressState.Idle:
                if (IsSafe(playerPosition, inCombat))
                {
                    IsActive = false;
                    Status = "已离开临时危命任务区域并脱战。";
                    return FateEgressOutcome.Safe;
                }

                if (!StartNextPath(playerPosition))
                {
                    IsActive = false;
                    Status = "无法生成可通行的撤离路线。";
                    return FateEgressOutcome.Failed;
                }
                return FateEgressOutcome.Running;

            case EgressState.Pathfinding:
                TickPathfinding(playerPosition);
                return FateEgressOutcome.Running;

            case EgressState.Moving:
                TickMoving(playerPosition, inCombat);
                return FateEgressOutcome.Running;

            case EgressState.Stopping:
                return TickStopping(playerPosition, inCombat);

            default:
                return FateEgressOutcome.Running;
        }
    }

    internal void Reset()
    {
        if (pathOwned)
            StopOwnedVnavActivity();

        DisposePathRequest();
        state = EgressState.Idle;
        stopDisposition = StopDisposition.None;
        fateCenter = default;
        fateRadius = 0f;
        candidateAttempt = 0;
        destination = default;
        segmentStart = default;
        progressAnchor = default;
        stateDeadline = DateTime.MinValue;
        progressDeadline = DateTime.MinValue;
        movementStartedAt = DateTime.MinValue;
        pathStarted = false;
        pathOwned = false;
        stopReason = string.Empty;
        IsActive = false;
        Status = string.Empty;
    }

    private void TickPathfinding(Vector3 playerPosition)
    {
        var now = DateTime.Now;
        if (now >= stateDeadline)
        {
            ++candidateAttempt;
            BeginStop(StopDisposition.Retry, $"寻路超过 {PathfindTimeoutSeconds:F0} 秒", now);
            return;
        }

        if (pathTask == null || !pathTask.IsCompleted)
            return;

        try
        {
            if (pathTask.IsCanceled)
            {
                ++candidateAttempt;
                BeginStop(StopDisposition.Retry, "已取消寻路请求", now);
                return;
            }

            var path = pathTask.GetAwaiter().GetResult();
            if (path.Count == 0)
            {
                ++candidateAttempt;
                BeginStop(StopDisposition.Retry, "vnav 返回的撤离路线为空", now);
                return;
            }

            if (PathRegressesTowardFate(path, playerPosition))
            {
                ++candidateAttempt;
                BeginStop(StopDisposition.Retry, "候选路线折返任务区域", now);
                return;
            }

            VNavmesh.Path.MoveTo(path, false);
            pathStarted = true;
            segmentStart = playerPosition;
            progressAnchor = playerPosition;
            progressDeadline = now.AddSeconds(MovementProgressTimeoutSeconds);
            movementStartedAt = now;
            state = EgressState.Moving;
            Status = $"正在向 {FormatPosition(destination)} 撤离。";
            Service.PluginLog.Verbose($"[ZodiacBuddy/FATE] Filler egress vnav path started with {path.Count} scoped point(s) toward {FormatPosition(destination)}.");
        }
        catch (Exception exception)
        {
            ++candidateAttempt;
            BeginStop(StopDisposition.Retry, $"寻路失败（{exception.Message}）", now);
        }
    }

    private void TickMoving(Vector3 playerPosition, bool inCombat)
    {
        var now = DateTime.Now;
        if (IsSafe(playerPosition, inCombat))
        {
            BeginStop(StopDisposition.Safe, "已离开任务范围并脱战", now);
            return;
        }

        if (HorizontalDistanceSquared(progressAnchor, playerPosition) >= ProgressDistance * ProgressDistance)
        {
            progressAnchor = playerPosition;
            progressDeadline = now.AddSeconds(MovementProgressTimeoutSeconds);
        }
        else if (now >= progressDeadline)
        {
            ++candidateAttempt;
            BeginStop(StopDisposition.Retry, $"角色在 {MovementProgressTimeoutSeconds:F0} 秒内移动不足 {ProgressDistance:F1} 米", now);
            return;
        }

        var arrived = HorizontalDistanceSquared(playerPosition, destination) <= ArrivalDistance * ArrivalDistance;
        if (!arrived)
        {
            if ((now - movementStartedAt).TotalSeconds < 0.5d)
                return;
            if (IsOwnedVnavActive())
                return;
        }

        var moved = MathF.Sqrt(HorizontalDistanceSquared(segmentStart, playerPosition));
        if (moved >= SuccessfulSegmentDistance)
            candidateAttempt = 0;
        else
            ++candidateAttempt;

        BeginStop(StopDisposition.Retry, arrived ? $"移动 {moved:F1} 米后抵达分段终点" : $"移动 {moved:F1} 米后撤离路线结束", now);
    }

    private FateEgressOutcome TickStopping(Vector3 playerPosition, bool inCombat)
    {
        var now = DateTime.Now;
        if (pathOwned && IsOwnedVnavActive())
        {
            if (now >= stateDeadline)
            {
                StopOwnedVnavActivity();
                stateDeadline = now.AddSeconds(StopRetrySeconds);
                Service.PluginLog.Warning("[ZodiacBuddy/FATE] Waiting for the scoped filler-egress vnav path to stop before changing movement ownership.");
            }
            return FateEgressOutcome.Running;
        }

        pathOwned = false;
        pathStarted = false;
        DisposePathRequest();
        var disposition = stopDisposition;
        stopDisposition = StopDisposition.None;

        if (disposition == StopDisposition.Safe || IsSafe(playerPosition, inCombat))
        {
            IsActive = false;
            state = EgressState.Idle;
            Status = "已离开临时危命任务区域并脱战。";
            Service.PluginLog.Verbose($"[ZodiacBuddy/FATE] Filler egress completed safely ({stopReason}).");
            stopReason = string.Empty;
            return FateEgressOutcome.Safe;
        }

        if (disposition == StopDisposition.Failed || candidateAttempt >= MaxCandidateAttempts)
        {
            IsActive = false;
            state = EgressState.Idle;
            Status = candidateAttempt >= MaxCandidateAttempts
                ? $"已尝试 {MaxCandidateAttempts} 次，仍无法撤离。"
                : $"撤离失败（{stopReason}）。";
            Service.PluginLog.Warning($"[ZodiacBuddy/FATE] Filler egress failed ({stopReason}); candidateAttempts={candidateAttempt}/{MaxCandidateAttempts}.");
            stopReason = string.Empty;
            return FateEgressOutcome.Failed;
        }

        state = EgressState.Idle;
        Status = $"{stopReason}，继续撤离。";
        stopReason = string.Empty;
        return FateEgressOutcome.Running;
    }

    private bool StartNextPath(Vector3 playerPosition)
    {
        if (candidateAttempt >= MaxCandidateAttempts)
            return false;

        try
        {
            if (!VNavmesh.Enabled || !VNavmesh.Nav.IsReady())
            {
                Service.PluginLog.Warning("[ZodiacBuddy/FATE] Cannot begin filler egress because vnavmesh is not ready.");
                return false;
            }
        }
        catch (Exception exception)
        {
            Service.PluginLog.Warning($"[ZodiacBuddy/FATE] Cannot query vnavmesh readiness for filler egress: {exception.Message}");
            return false;
        }

        while (candidateAttempt < MaxCandidateAttempts)
        {
            var candidate = ResolveCandidate(playerPosition, candidateAttempt);
            if (candidate is not Vector3 resolved)
            {
                ++candidateAttempt;
                continue;
            }

            try
            {
                DisposePathRequest();
                pathCancellation = new CancellationTokenSource();
                pathTask = VNavmesh.Nav.PathfindCancelable(playerPosition, resolved, false, pathCancellation.Token);
                pathOwned = true;
                pathStarted = false;
                destination = resolved;
                state = EgressState.Pathfinding;
                stateDeadline = DateTime.Now.AddSeconds(PathfindTimeoutSeconds);
                Status = $"正在规划前往 {FormatPosition(resolved)} 的撤离路线。";
                Service.PluginLog.Verbose($"[ZodiacBuddy/FATE] Scoped filler-egress pathfinding started candidate={candidateAttempt + 1}/{MaxCandidateAttempts} destination={FormatPosition(resolved)} centerDistance={HorizontalDistance(playerPosition, fateCenter):F1}y radius={fateRadius:F1}y.");
                return true;
            }
            catch (Exception exception)
            {
                DisposePathRequest();
                pathOwned = false;
                ++candidateAttempt;
                Service.PluginLog.Warning($"[ZodiacBuddy/FATE] Could not start filler-egress candidate path: {exception.Message}");
            }
        }

        return false;
    }

    private Vector3? ResolveCandidate(Vector3 playerPosition, int attempt)
    {
        var outward = new Vector2(playerPosition.X - fateCenter.X, playerPosition.Z - fateCenter.Z);
        if (outward.LengthSquared() < 0.01f)
            outward = Vector2.UnitX;
        else
            outward = Vector2.Normalize(outward);

        var angle = CandidateAngles[attempt % CandidateAngles.Length];
        var ring = attempt / CandidateAngles.Length;
        var cos = MathF.Cos(angle);
        var sin = MathF.Sin(angle);
        var direction = new Vector2(
            outward.X * cos - outward.Y * sin,
            outward.X * sin + outward.Y * cos);
        var currentRadius = HorizontalDistance(playerPosition, fateCenter);
        var targetRadius = Math.Max(fateRadius + PathTargetMargin, currentRadius + ExtensionDistance) + ring * 12f;
        var candidate = new Vector3(
            fateCenter.X + direction.X * targetRadius,
            playerPosition.Y,
            fateCenter.Z + direction.Y * targetRadius);
        var floorProbe = new Vector3(candidate.X, playerPosition.Y + 4f, candidate.Z);
        var resolved = ResolveReachableGround(floorProbe, candidate, playerPosition.Y);
        if (resolved is not Vector3 point)
            return null;

        var minimumRadius = Math.Max(fateRadius + SafeOutsideMargin, currentRadius + 6f);
        if (HorizontalDistance(point, fateCenter) < minimumRadius)
            return null;

        return point;
    }

    private static Vector3? ResolveReachableGround(Vector3 floorProbe, Vector3 reachableProbe, float playerY)
    {
        try
        {
            var floor = VNavmesh.Query.Mesh.PointOnFloor(floorProbe, false, 8f);
            if (floor is Vector3 floorPoint && MathF.Abs(floorPoint.Y - playerY) <= ProjectionVerticalTolerance)
                return floorPoint;

            var reachable = VNavmesh.Query.Mesh.NearestPointReachable(reachableProbe, 16f, ProjectionVerticalTolerance);
            if (reachable is Vector3 reachablePoint && MathF.Abs(reachablePoint.Y - playerY) <= ProjectionVerticalTolerance)
                return reachablePoint;
        }
        catch (Exception exception)
        {
            Service.PluginLog.Verbose($"[ZodiacBuddy/FATE] Could not project filler-egress candidate onto reachable navmesh: {exception.Message}");
        }

        return null;
    }

    private bool PathRegressesTowardFate(List<Vector3> path, Vector3 playerPosition)
    {
        var startRadius = HorizontalDistance(playerPosition, fateCenter);
        var minimumAllowedRadius = startRadius >= fateRadius
            ? fateRadius
            : Math.Max(0f, startRadius - 6f);
        return path.Any(point => HorizontalDistance(point, fateCenter) < minimumAllowedRadius);
    }

    private bool IsSafe(Vector3 playerPosition, bool inCombat)
        => !inCombat && HorizontalDistance(playerPosition, fateCenter) >= fateRadius + SafeOutsideMargin;

    private void BeginStop(StopDisposition disposition, string reason, DateTime now)
    {
        stopDisposition = disposition;
        stopReason = reason;
        if (pathOwned)
            StopOwnedVnavActivity();
        state = EgressState.Stopping;
        stateDeadline = now.AddSeconds(StopRetrySeconds);
        Status = "正在停止 vnav 撤离导航，准备切换任务。";
    }

    private bool IsOwnedVnavActive()
    {
        if (pathTask != null && !pathTask.IsCompleted)
            return true;
        if (!pathStarted)
            return false;
        try
        {
            return VNavmesh.Path.IsRunning();
        }
        catch
        {
            return false;
        }
    }

    private void StopOwnedVnavActivity()
    {
        if (pathCancellation != null && !pathCancellation.IsCancellationRequested)
        {
            try
            {
                pathCancellation.Cancel();
            }
            catch (Exception exception)
            {
                Service.PluginLog.Warning($"[ZodiacBuddy/FATE] Could not cancel scoped filler-egress path request: {exception.Message}");
            }
        }

        if (!pathStarted)
            return;

        try
        {
            if (VNavmesh.Path.IsRunning())
                VNavmesh.Path.Stop();
        }
        catch (Exception exception)
        {
            Service.PluginLog.Warning($"[ZodiacBuddy/FATE] Could not stop filler-egress vnav path: {exception.Message}");
        }
    }

    private void DisposePathRequest()
    {
        pathTask = null;
        pathCancellation?.Dispose();
        pathCancellation = null;
    }

    private static float HorizontalDistance(Vector3 first, Vector3 second)
        => MathF.Sqrt(HorizontalDistanceSquared(first, second));

    private static float HorizontalDistanceSquared(Vector3 first, Vector3 second)
    {
        var x = first.X - second.X;
        var z = first.Z - second.Z;
        return x * x + z * z;
    }

    private static string FormatPosition(Vector3 position)
        => $"({position.X:F1}, {position.Y:F1}, {position.Z:F1})";

    private enum EgressState
    {
        Idle,
        Pathfinding,
        Moving,
        Stopping,
    }

    private enum StopDisposition
    {
        None,
        Retry,
        Safe,
        Failed,
    }
}
