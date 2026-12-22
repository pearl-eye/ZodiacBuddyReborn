using Dalamud.Game.ClientState.Fates;
using ZodiacBuddy.Stages.Animus;
using ZodiacBuddy.Systems.Fates;
using ZodiacBuddy.Systems.Leves;

namespace ZodiacBuddy;

internal static class StatusText
{
    internal static string DisplayName(this AnimusNavigationResult value) => value switch
    {
        AnimusNavigationResult.Rejected => "请求被拒绝",
        AnimusNavigationResult.NavmeshUnavailable => "导航网格不可用",
        AnimusNavigationResult.NavmeshReadinessTimedOut => "等待导航网格超时",
        AnimusNavigationResult.StartupTimedOut => "启动超时",
        AnimusNavigationResult.StoppedBeforeArrival => "抵达前已停止",
        AnimusNavigationResult.Arrived => "已抵达",
        AnimusNavigationResult.Cancelled => "已取消",
        _ => value.ToString(),
    };

    internal static string DisplayName(this FateState value) => value switch
    {
        FateState.Preparing => "准备中",
        FateState.Running => "进行中",
        FateState.Ending => "即将结束",
        FateState.Ended => "已结束",
        FateState.Failed => "失败",
        _ => $"未知状态（{(int)value}）",
    };

    internal static string DisplayName(this FateAutomationState value) => value switch
    {
        FateAutomationState.Idle => "空闲",
        FateAutomationState.AwaitingZone => "等待切换区域",
        FateAutomationState.Probing => "检查任务",
        FateAutomationState.AwaitingNavmesh => "等待导航网格",
        FateAutomationState.Resolving => "查找目标",
        FateAutomationState.Traveling => "移动中",
        FateAutomationState.StartingNpc => "与触发人对话",
        FateAutomationState.Fighting => "战斗中",
        FateAutomationState.ClearingAggro => "清理敌人",
        FateAutomationState.PreemptionUnsync => "正在解除同步",
        FateAutomationState.PreemptionEgress => "正在撤离",
        FateAutomationState.AwaitingExternalConfirmation => "等待外部确认",
        FateAutomationState.Completed => "已完成",
        FateAutomationState.Unavailable => "不可用",
        FateAutomationState.RetryLater => "稍后重试",
        FateAutomationState.Failed => "失败",
        FateAutomationState.Preempted => "已切换任务",
        FateAutomationState.Cancelled => "已取消",
        _ => value.ToString(),
    };

    internal static string DisplayName(this FateExecutionPurpose value) => value switch
    {
        FateExecutionPurpose.None => "无",
        FateExecutionPurpose.RequiredObjective => "文书目标",
        FateExecutionPurpose.DebugTarget => "测试目标",
        FateExecutionPurpose.Filler => "临时任务",
        FateExecutionPurpose.GeneralGrinder => "常规连刷",
        FateExecutionPurpose.DebugFiller => "临时任务测试",
        _ => value.ToString(),
    };

    internal static string DisplayName(this FateExecutionResultKind value) => value switch
    {
        FateExecutionResultKind.None => "无",
        FateExecutionResultKind.Completed => "已完成",
        FateExecutionResultKind.EndedOrFailed => "已结束或失败",
        FateExecutionResultKind.Unavailable => "不可用",
        FateExecutionResultKind.UnsupportedMechanic => "不支持该机制",
        FateExecutionResultKind.RetryLater => "稍后重试",
        FateExecutionResultKind.Preempted => "已切换任务",
        FateExecutionResultKind.Cancelled => "已取消",
        FateExecutionResultKind.ExecutionFailure => "执行失败",
        _ => value.ToString(),
    };

    internal static string DisplayName(this FateGrindingMode value) => value switch
    {
        FateGrindingMode.None => "未开启",
        FateGrindingMode.WaitForSelectedTarget => "等待指定目标",
        FateGrindingMode.General => "常规连刷",
        _ => value.ToString(),
    };

    internal static string DisplayName(this FateOpportunityClass value) => value switch
    {
        FateOpportunityClass.ClosingViable => "即将结束但仍可参与",
        FateOpportunityClass.Comfortable => "时间充足",
        FateOpportunityClass.LateRisk => "可能赶不上",
        FateOpportunityClass.LikelyMissed => "很可能错过",
        _ => value.ToString(),
    };

    internal static string DisplayName(this FateCandidateRejectionReason value) => value switch
    {
        FateCandidateRejectionReason.None => "无",
        FateCandidateRejectionReason.InvalidFateId => "编号无效",
        FateCandidateRejectionReason.Excluded => "已排除",
        FateCandidateRejectionReason.InactiveState => "未开启",
        FateCandidateRejectionReason.Backoff => "暂时跳过",
        FateCandidateRejectionReason.UserBlacklisted => "黑名单",
        FateCandidateRejectionReason.InsufficientTimeRemaining => "剩余时间不足",
        FateCandidateRejectionReason.ProgressAboveMaximum => "进度过高",
        _ => value.ToString(),
    };

    internal static string DisplayName(this LeveAutomationState value) => value switch
    {
        LeveAutomationState.Idle => "空闲",
        LeveAutomationState.TravelingToIssuer => "前往发行人处",
        LeveAutomationState.Acquiring => "接取任务",
        LeveAutomationState.TravelingToStart => "前往起始地点",
        LeveAutomationState.Initiating => "开始任务",
        LeveAutomationState.Active => "执行中",
        LeveAutomationState.Returning => "返回中",
        LeveAutomationState.CollectingReward => "领取报酬",
        LeveAutomationState.AwaitingBookCredit => "等待文书记录",
        LeveAutomationState.UnavailableClosing => "正在关闭菜单",
        LeveAutomationState.Complete => "已完成",
        LeveAutomationState.Unavailable => "不可用",
        LeveAutomationState.Failed => "失败",
        _ => value.ToString(),
    };
}
