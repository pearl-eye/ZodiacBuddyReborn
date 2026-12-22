using Dalamud.Bindings.ImGui;
using System;
using System.Linq;
using System.Numerics;
using ECommons.GameHelpers;
using ZodiacBuddy.Stages.Animus.Data;
using ZodiacBuddy.Systems.Fates;

namespace ZodiacBuddy.Stages.Animus;

internal sealed class FateGrinderWindow : PluginWindow
{
    private readonly AnimusAutomationFacade automation;
    private readonly FateGrinderMultiPullWindow multiPullWindow;
    private int manualFateId;
    private bool rsrRestoreConflict;
    private string rsrPresetMessage = string.Empty;

    internal FateGrinderWindow(AnimusAutomationFacade automation, FateGrinderMultiPullWindow multiPullWindow) : base("ZodiacBuddy 危命任务连刷", new(920, 740), new(580, 420))
    {
        this.automation = automation;
        this.multiPullWindow = multiPullWindow;
    }

    protected override void DrawContents()
    {
        var grinder = automation.GetFateGrindingSnapshot();
        var executor = automation.GetFateDebugSnapshot();
        var generalActive = grinder.Active && grinder.Mode == FateGrindingMode.General;

        DrawControls(grinder, executor, generalActive);
        ImGui.Separator();
        DrawSelectionPolicy();
        ImGui.Separator();
        DrawTravelPolicy();
        ImGui.Separator();
        DrawCombatPolicy(generalActive);
        ImGui.Separator();
        DrawLiveFates(grinder);
        ImGui.Separator();
        DrawBlacklist();
    }

    private void DrawControls(FateGrindingSnapshot grinder, FateAutomationSnapshot executor, bool generalActive)
    {
        var state = grinder.Active ? grinder.Mode.DisplayName() : "未开启";
        ImGui.Text($"区域 {Service.ClientState.TerritoryType}　连刷模式 {state}　尝试次数 {grinder.FillerAttempts}");

        if (grinder.ActiveFillerFateId != 0)
            ImGui.Text($"当前任务　{FateMetadata.GetName(grinder.ActiveFillerFateId)} [{grinder.ActiveFillerFateId}]");

        if (!string.IsNullOrWhiteSpace(grinder.Status))
            ImGui.TextWrapped($"状态　{grinder.Status}");

        if (grinder.LastResult.Kind != FateExecutionResultKind.None)
            ImGui.TextWrapped($"上次结果　{grinder.LastResult.Kind.DisplayName()} - {grinder.LastResult.Status}");

        ImGui.Spacing();
        if (generalActive)
        {
            if (ImGui.Button("停止连刷"))
                automation.StopGeneralFateGrinding();
        }
        else if (!grinder.Active && IsExecutorTerminal(executor.State))
        {
            if (ImGui.Button("开始连刷"))
                automation.StartGeneralFateGrinding();
            ImGui.SameLine();
            ImGui.TextDisabled("仅当前区域");
        }
        else if (grinder.Active)
        {
            ImGui.TextDisabled("其他危命任务模式正在运行。");
        }
        else
        {
            ImGui.TextDisabled("正在执行危命任务。");
        }
    }

    private static void DrawSelectionPolicy()
    {
        if (!ImGui.CollapsingHeader("任务筛选", ImGuiTreeNodeFlags.DefaultOpen))
            return;

        var config = Service.Configuration.FateGrinder;

        var minimumRemaining = config.MinimumTimeRemainingSeconds;
        ImGui.SetNextItemWidth(8f * ImGui.GetFontSize());
        if (ImGui.InputInt("最短剩余时间（秒）", ref minimumRemaining, 15, 60))
        {
            config.MinimumTimeRemainingSeconds = Math.Clamp(minimumRemaining, 0, FateGrinderConfiguration.MaximumConfigurableTimeRemainingSeconds);
            Service.Configuration.Save();
        }
        ImGui.SameLine();
        ImGui.TextDisabled($"设为 0 可关闭，默认 {FateGrinderConfiguration.RecommendedMinimumTimeRemainingSeconds}");

        var maximumProgress = config.MaximumProgressPercent;
        ImGui.SetNextItemWidth(8f * ImGui.GetFontSize());
        if (ImGui.InputInt("进度上限（%）", ref maximumProgress, 1, 5))
        {
            config.MaximumProgressPercent = Math.Clamp(maximumProgress, 0, 100);
            Service.Configuration.Save();
        }
        ImGui.SameLine();
        ImGui.TextDisabled($"设为 100 可关闭，默认 {FateGrinderConfiguration.RecommendedMaximumProgressPercent}");

        var preferBonus = config.PreferBonusFates;
        if (ImGui.Checkbox("优先选择有加成的危命任务", ref preferBonus))
        {
            config.PreferBonusFates = preferBonus;
            Service.Configuration.Save();
        }

        if (ImGui.Button("重置筛选条件"))
        {
            config.ResetRecommendedSelectionDefaults();
            Service.Configuration.Save();
        }
    }

    private static void DrawTravelPolicy()
    {
        if (!ImGui.CollapsingHeader("移动方式", ImGuiTreeNodeFlags.DefaultOpen))
            return;

        var config = Service.Configuration.FateGrinder;
        var useTeleports = config.UseTeleportsWhenBeneficial;
        if (ImGui.Checkbox("传送可节省时间时使用以太之光", ref useTeleports))
        {
            config.UseTeleportsWhenBeneficial = useTeleports;
            Service.Configuration.Save();
        }

        if (Service.Configuration.DisableTeleport)
            ImGui.TextDisabled("已在常规设置中禁用传送。");

        if (ImGui.Button("重置移动设置"))
        {
            config.ResetRecommendedTravelDefaults();
            Service.Configuration.Save();
        }
    }

    private void DrawCombatPolicy(bool generalActive)
    {
        if (!ImGui.CollapsingHeader("实验性战斗功能", ImGuiTreeNodeFlags.DefaultOpen))
            return;

        var config = Service.Configuration.FateGrinder;
        var experimental = config.ExperimentalCombat;
        if (ImGui.Checkbox("启用实验性连刷战斗模式", ref experimental))
        {
            config.ExperimentalCombat = experimental;
            Service.Configuration.Save();
        }
        ImGui.TextWrapped("普通敌人优先最近目标，首领优先最大生命值最高的目标，特殊任务沿用原战斗方式。");

        var multiPull = config.MultiPullEnabled;
        if (ImGui.Checkbox("按职业设置拉怪数量", ref multiPull))
        {
            config.MultiPullEnabled = multiPull;
            Service.Configuration.Save();
        }

        var classJobId = Player.Object?.ClassJob.RowId ?? 0;
        var packSize = FateGrinderMultiPullProfiles.GetPackSize(config, classJobId);
        ImGui.SameLine();
        ImGui.TextDisabled($"{FateGrinderMultiPullProfiles.GetAbbreviation(classJobId)}　拉怪数量 {packSize}　半径 {config.EffectiveMultiPullRadius:F0} 米");
        if (ImGui.Button("职业设置…"))
            multiPullWindow.IsOpen = true;

        ImGui.Spacing();
        ImGui.Text("RSR 预设");
        ImGui.TextWrapped($"ZBR 预设　{FateGrinderRsrPresetManager.Format(FateGrinderRsrPresetManager.DesiredSettings)}");

        if (FateGrinderRsrPresetManager.TryReadCurrent(out var current, out var readError))
            ImGui.TextWrapped($"当前设置　{FateGrinderRsrPresetManager.Format(current)}");
        else
            ImGui.TextWrapped($"无法读取当前设置（{readError}）");

        var backup = config.RsrSettingsBackup;
        if (backup.IsValid)
        {
            var forlorn = backup.HasForlornPrioritySnapshot
                ? OnOff(backup.OriginalForlornPriority)
                : "保持不变（旧版备份）";
            ImGui.TextWrapped(
                $"还原点　敌对目标 {FateGrinderRsrPresetManager.FormatHostileType(backup.OriginalHostileType)}　" +
                $"忽略非任务敌人 {OnOff(backup.OriginalIgnoreNonFateInFate)}　优先迷失者 {forlorn}");
        }

        if (generalActive)
            ImGui.TextDisabled("请先停止连刷，再修改 RSR 的持久设置。");

        ImGui.BeginDisabled(generalActive);
        if (!backup.IsValid)
        {
            if (ImGui.Button("应用 ZBR 的 RSR 预设"))
            {
                rsrRestoreConflict = false;
                FateGrinderRsrPresetManager.TryApply(out rsrPresetMessage);
            }
        }
        else
        {
            if (!backup.HasForlornPrioritySnapshot)
            {
                if (ImGui.Button("升级 ZBR 的 RSR 预设"))
                {
                    rsrRestoreConflict = false;
                    FateGrinderRsrPresetManager.TryApply(out rsrPresetMessage);
                }
                ImGui.SameLine();
            }

            if (ImGui.Button("还原 RSR 设置"))
            {
                var result = FateGrinderRsrPresetManager.TryRestore(false, out rsrPresetMessage);
                rsrRestoreConflict = result == FateGrinderRsrRestoreResult.Conflict;
            }

            if (rsrRestoreConflict)
            {
                ImGui.TextWrapped(rsrPresetMessage);
                if (ImGui.Button("仍要还原"))
                {
                    var result = FateGrinderRsrPresetManager.TryRestore(true, out rsrPresetMessage);
                    rsrRestoreConflict = result == FateGrinderRsrRestoreResult.Conflict;
                }
                ImGui.SameLine();
                if (ImGui.Button("保留当前设置"))
                {
                    FateGrinderRsrPresetManager.KeepCurrentAndClearBackup();
                    rsrRestoreConflict = false;
                    rsrPresetMessage = "已保留当前 RSR 设置并清除还原点。";
                }
            }
        }
        ImGui.EndDisabled();

        if (!string.IsNullOrWhiteSpace(rsrPresetMessage) && !rsrRestoreConflict)
            ImGui.TextWrapped(rsrPresetMessage);

        if (config.ExperimentalCombat && !FateGrinderRsrPresetManager.AreDesiredSettingsActive(out var presetDetail))
            ImGui.TextWrapped($"已切换回原战斗方式。{presetDetail}");
    }

    private void DrawLiveFates(FateGrindingSnapshot grinder)
    {
        var live = automation.GetLiveFateDiagnostics();
        if (!ImGui.CollapsingHeader($"当前危命任务（{live.Count}）", ImGuiTreeNodeFlags.DefaultOpen))
            return;

        if (!ImGui.BeginChild("GrinderLiveFates", new Vector2(0f, 8f * ImGui.GetTextLineHeightWithSpacing()), true))
        {
            ImGui.EndChild();
            return;
        }

        foreach (var fate in live)
        {
            var blacklisted = Service.Configuration.FateGrinderBlacklist.Contains(fate.FateId);
            ImGui.PushID(fate.FateId);
            if (ImGui.Checkbox("##Blacklist", ref blacklisted))
                SetBlacklisted(fate.FateId, blacklisted);
            ImGui.SameLine();

            var distance = fate.Distance == float.MaxValue ? "?" : $"{fate.Distance:F1} 米";
            var remaining = FormatRemainingTime(fate.TimeRemainingSeconds);
            var flags = fate.IsRequiredTarget
                ? " [文书]"
                : fate.IsKnownPrerequisite
                    ? " [前置]"
                    : string.Empty;
            var active = grinder.ActiveFillerFateId == fate.FateId ? " [执行中]" : string.Empty;
            ImGui.TextWrapped($"{fate.Name} [{fate.FateId}]　{fate.State.DisplayName()} {fate.Progress}%　{remaining}　{distance}{flags}{active}");
            ImGui.PopID();
        }

        ImGui.EndChild();
    }

    private void DrawBlacklist()
    {
        if (!ImGui.CollapsingHeader("黑名单"))
            return;

        ImGui.TextDisabled("仅影响可选任务和普通连刷。文书必做任务不受黑名单限制。");
        ImGui.SetNextItemWidth(8f * ImGui.GetFontSize());
        ImGui.InputInt("危命任务编号", ref manualFateId, 0, 0);
        ImGui.SameLine();
        if (ImGui.Button("添加"))
        {
            if (manualFateId is > 0 and <= ushort.MaxValue)
            {
                SetBlacklisted((ushort)manualFateId, true);
                manualFateId = 0;
            }
            else
            {
                ZodiacBuddyPlugin.PrintError("请输入 1 至 65535 之间的危命任务编号。");
            }
        }

        var blacklist = Service.Configuration.FateGrinderBlacklist
            .OrderBy(id => FateMetadata.GetName(id), StringComparer.OrdinalIgnoreCase)
            .ThenBy(id => id)
            .ToArray();

        if (blacklist.Length == 0)
        {
            ImGui.TextDisabled("暂无");
            return;
        }

        if (ImGui.BeginChild("FateGrinderBlacklist", new Vector2(0f, 5f * ImGui.GetTextLineHeightWithSpacing()), true))
        {
            foreach (var fateId in blacklist)
            {
                ImGui.PushID(fateId);
                if (ImGui.SmallButton("移除"))
                {
                    SetBlacklisted(fateId, false);
                    ImGui.PopID();
                    break;
                }
                ImGui.SameLine();
                ImGui.Text($"{FateMetadata.GetName(fateId)} [{fateId}]");
                ImGui.PopID();
            }
        }
        ImGui.EndChild();
    }

    private static void SetBlacklisted(ushort fateId, bool blacklisted)
    {
        var changed = blacklisted
            ? Service.Configuration.FateGrinderBlacklist.Add(fateId)
            : Service.Configuration.FateGrinderBlacklist.Remove(fateId);
        if (!changed)
            return;

        Service.Configuration.Save();
        Service.PluginLog.Verbose($"[ZodiacBuddy/FATE-GRINDER] FateId={fateId} '{FateMetadata.GetName(fateId)}' user blacklist={(blacklisted ? "enabled" : "disabled")}.");
    }

    private static string FormatRemainingTime(long seconds)
    {
        if (seconds < 0)
            return "?";

        var remaining = TimeSpan.FromSeconds(seconds);
        return remaining.TotalHours >= 1
            ? $"{(int)remaining.TotalHours}:{remaining.Minutes:00}:{remaining.Seconds:00}"
            : $"{(int)remaining.TotalMinutes}:{remaining.Seconds:00}";
    }

    private static string OnOff(bool value) => value ? "开" : "关";

    private static bool IsExecutorTerminal(FateAutomationState state)
        => state is FateAutomationState.Idle
            or FateAutomationState.Completed
            or FateAutomationState.Unavailable
            or FateAutomationState.RetryLater
            or FateAutomationState.Failed
            or FateAutomationState.Preempted
            or FateAutomationState.Cancelled;
}
