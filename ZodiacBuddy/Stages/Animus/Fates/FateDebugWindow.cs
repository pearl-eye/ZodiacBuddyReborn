using Dalamud.Bindings.ImGui;
using System;
using System.Linq;
using System.Numerics;
using ZodiacBuddy.Stages.Animus.Data;
using ZodiacBuddy.Systems.Fates;

namespace ZodiacBuddy.Stages.Animus;

internal sealed class FateDebugWindow : PluginWindow
{
    private readonly AnimusAutomationFacade automation;
    private string filter = string.Empty;
    private uint selectedFateId;
    private ushort selectedLiveFateId;
    private bool grindWhenUnavailable = true;

    internal FateDebugWindow(AnimusAutomationFacade automation) : base("ZodiacBuddy 危命任务测试", new(1050, 810), new(600, 400))
    {
        this.automation = automation;
    }

    protected override void DrawContents()
    {
        var snapshot = automation.GetFateDebugSnapshot();
        var grinder = automation.GetFateGrindingSnapshot();

        ImGui.TextWrapped("使用黄道文书的危命任务执行逻辑进行测试。等待指定目标时可先刷同一区域的其他危命任务。持续连刷和黑名单请在连刷窗口中设置。");
        ImGui.Spacing();

        DrawExecutionStatus(snapshot, grinder);
        ImGui.Separator();
        DrawBookTargetHarness(snapshot, grinder);
        ImGui.Separator();
        DrawLiveFateHarness(snapshot, grinder);
    }

    private void DrawExecutionStatus(FateAutomationSnapshot snapshot, FateGrindingSnapshot grinder)
    {
        if (!ImGui.CollapsingHeader("任务与连刷状态", ImGuiTreeNodeFlags.DefaultOpen))
            return;

        ImGui.TextWrapped($"执行状态 {snapshot.State.DisplayName()}　用途 {snapshot.Purpose.DisplayName()}");
        if (snapshot.TargetFateId != 0)
            ImGui.Text($"指定任务 {snapshot.TargetName}（{snapshot.TargetFateId}）");
        if (snapshot.WorkingFateId != 0)
            ImGui.TextWrapped($"当前任务 {FateMetadata.GetName(snapshot.WorkingFateId)}（{snapshot.WorkingFateId}）{(snapshot.WorkingPrerequisite ? " [前置]" : string.Empty)}");
        ImGui.TextWrapped($"当前操作　{snapshot.Status}");

        if (snapshot.RuntimeResult.Kind != FateExecutionResultKind.None)
            ImGui.TextWrapped($"执行结果　{snapshot.RuntimeResult.Kind.DisplayName()} - {snapshot.RuntimeResult.Status}");
        if (snapshot.FinalResult.Kind != FateExecutionResultKind.None)
            ImGui.TextWrapped($"最终结果　{snapshot.FinalResult.Kind.DisplayName()} - {snapshot.FinalResult.Status}");

        ImGui.Spacing();
        ImGui.Text($"连刷模式　{(grinder.Active ? grinder.Mode.DisplayName() : "未开启")}");
        if (grinder.DesiredFateId != 0)
            ImGui.TextWrapped($"等待目标 {FateMetadata.GetName(grinder.DesiredFateId)}（{grinder.DesiredFateId}）");
        if (grinder.ActiveFillerFateId != 0)
            ImGui.TextWrapped($"临时任务 {FateMetadata.GetName(grinder.ActiveFillerFateId)}（{grinder.ActiveFillerFateId}）");
        ImGui.Text($"本次尝试的临时任务数　{grinder.FillerAttempts}");
        ImGui.TextWrapped($"连刷状态　{grinder.Status}");
        if (grinder.LastResult.Kind != FateExecutionResultKind.None)
            ImGui.TextWrapped($"上次任务结果　{grinder.LastResult.Kind.DisplayName()} - {grinder.LastResult.Status}");

        var executorActive = !IsExecutorTerminal(snapshot.State);
        if (executorActive && ImGui.Button("停止当前危命任务"))
            automation.CancelFateDebugRun();

        if (grinder.Active)
        {
            if (executorActive)
                ImGui.SameLine();
            if (ImGui.Button("停止连刷"))
                automation.StopFateGrinding();
        }
    }

    private void DrawBookTargetHarness(FateAutomationSnapshot snapshot, FateGrindingSnapshot grinder)
    {
        if (!ImGui.CollapsingHeader("黄道文书目标测试", ImGuiTreeNodeFlags.DefaultOpen))
            return;

        ImGui.Checkbox("等待指定目标时先刷本区域的其他危命任务", ref grindWhenUnavailable);
        ImGui.TextDisabled("优先检查指定任务。若尚未出现，将尝试执行同一区域的其他危命任务，目标或前置任务出现后立即切换。");
        ImGui.Spacing();

        ImGui.SetNextItemWidth(-1f);
        ImGui.InputTextWithHint("##FateFilter", "输入任务名称、区域或编号筛选", ref filter, 128);

        var allTargets = automation.GetDebugFateTargets();
        var targets = allTargets.Where(target => MatchesFilter(target, filter)).ToArray();
        if (ImGui.BeginChild("BookFateList", new Vector2(0f, 6f * ImGui.GetTextLineHeightWithSpacing()), true))
        {
            foreach (var target in targets)
            {
                var prerequisite = FateMetadata.GetPrerequisite(checked((ushort)target.FateId));
                var label = prerequisite == 0
                    ? $"{target.Name}  [{target.FateId}]  -  {target.ZoneName}"
                    : $"{target.Name}  [{target.FateId}]  -  {target.ZoneName}（前置任务 {FateMetadata.GetName(prerequisite)} [{prerequisite}]）";
                if (ImGui.Selectable(label, selectedFateId == target.FateId))
                    selectedFateId = target.FateId;
            }
        }
        ImGui.EndChild();

        var selected = allTargets.FirstOrDefault(target => target.FateId == selectedFateId);
        if (selected.FateId == 0)
        {
            ImGui.TextDisabled("请在上方选择一个文书危命任务。");
            return;
        }

        DrawBookTargetDetails(selected);
        var canStart = !grinder.Active && IsExecutorTerminal(snapshot.State);
        if (canStart)
        {
            var label = grindWhenUnavailable ? "测试所选任务并在等待时连刷" : "测试所选任务";
            if (ImGui.Button(label))
            {
                if (grindWhenUnavailable)
                    automation.StartDebugFateWithGrinding(selected.FateId);
                else
                    automation.StartDebugFate(selected.FateId);
            }
            ImGui.SameLine();
            if (ImGui.Button("在地图上标记目标"))
                Service.GameGui.OpenMapWithMapLink(selected.Position);
        }
    }

    private static void DrawBookTargetDetails(FateObjectiveDefinition selected)
    {
        var fateId = checked((ushort)selected.FateId);
        var prereqId = FateMetadata.GetPrerequisite(fateId);
        ImGui.Text($"已选择 {selected.Name}（{selected.FateId}）- {selected.ZoneName}");
        if (prereqId != 0)
            ImGui.Text($"前置任务 {FateMetadata.GetName(prereqId)}（{prereqId}）");
        if (FateMetadata.GetFallbackSpawnerName(prereqId) is { } prerequisiteSpawner)
            ImGui.Text($"前置任务触发人　{prerequisiteSpawner}");
        if (FateMetadata.GetFallbackSpawnerName(fateId) is { } targetSpawner)
            ImGui.Text($"目标任务触发人　{targetSpawner}");
        if (FateMetadata.IsEscort(fateId))
            ImGui.TextDisabled("处理方式　跟随护送对象。");
        else if (FateMetadata.GetPrimaryCombatTargetName(fateId) is { } primaryCombatTarget)
        {
            if (FateMetadata.GetSecondaryCombatTargetName(fateId) is { } secondaryCombatTarget)
                ImGui.TextDisabled($"优先攻击顺序　{primaryCombatTarget} > {secondaryCombatTarget}。");
            else
                ImGui.TextDisabled($"优先攻击目标　{primaryCombatTarget}。");
        }
        else if (FateMetadata.PrefersEventObjects(fateId))
            ImGui.TextDisabled("优先与任务物件交互。");
    }

    private void DrawLiveFateHarness(FateAutomationSnapshot snapshot, FateGrindingSnapshot grinder)
    {
        if (!ImGui.CollapsingHeader("本区域危命任务与连刷", ImGuiTreeNodeFlags.DefaultOpen))
            return;

        ImGui.TextWrapped("这里列出卫月在本区域检测到的危命任务，可查看诊断信息或单次测试。持续连刷请使用危命任务连刷窗口。");
        ImGui.Spacing();

        var executorBusy = !IsExecutorTerminal(snapshot.State);
#if DEBUG
        if (ImGui.Button("打开危命任务连刷窗口"))
            Service.Plugin.OpenFateGrinderWindow();
        ImGui.TextDisabled("输入 /zgrind 可设置持续连刷和黑名单。此窗口用于诊断和单次测试。");
#endif

        var live = automation.GetLiveFateDiagnostics();
        ImGui.Text($"检测到的危命任务数　{live.Count}");
        if (ImGui.BeginChild("LiveFateList", new Vector2(0f, 7f * ImGui.GetTextLineHeightWithSpacing()), true))
        {
            foreach (var fate in live)
            {
                var distance = fate.Distance == float.MaxValue ? "?" : $"{fate.Distance:F1} 米";
                var mineGround = UsesUGhamaroGroundTravel(fate);
                var flags = fate.IsCurrentFate ? " [当前]" : fate.IsRequiredTarget ? " [文书]" : fate.IsKnownPrerequisite ? " [前置]" : mineGround ? " [矿山地面]" : string.Empty;
                var label = $"{fate.Name} [{fate.FateId}] {fate.State.DisplayName()} {fate.Progress}% {distance}{flags} | {fate.RuleName} | 敌 {fate.TaggedEnemies} 友 {fate.TaggedFriendlies} 物件 {fate.TaggedEventObjects}";
                if (ImGui.Selectable(label, selectedLiveFateId == fate.FateId))
                    selectedLiveFateId = fate.FateId;
            }
        }
        ImGui.EndChild();

        var selected = live.FirstOrDefault(fate => fate.FateId == selectedLiveFateId);
        if (selected.FateId == 0)
        {
            ImGui.TextDisabled("请选择一个危命任务，查看诊断信息或执行一次。");
            return;
        }

        ImGui.TextWrapped($"{selected.Name}（{selected.FateId}）　状态 {selected.State.DisplayName()}　进度 {selected.Progress}%　已交纳 {selected.HandInCount}");
        ImGui.TextWrapped($"规则 {selected.RuleName}（{selected.RuleRaw}）　扩展规则 {selected.FateRuleEx}");
        ImGui.TextWrapped($"等级 {selected.Level}-{selected.MaxLevel}　剩余 {selected.TimeRemainingSeconds} 秒 / 共 {selected.DurationSeconds} 秒　开始时间戳 {selected.StartTimeEpoch}　加成 {selected.HasBonus}");
        ImGui.TextWrapped($"区域 {selected.TerritoryTypeId}　图标 {selected.IconId}　地图图标 {selected.MapIconId}");
        ImGui.TextWrapped($"坐标（{selected.Position.X:F1}, {selected.Position.Y:F1}, {selected.Position.Z:F1}）　半径 {selected.Radius:F1}　距离 {(selected.Distance == float.MaxValue ? "?" : $"{selected.Distance:F1} 米")}");
        ImGui.TextWrapped($"当前任务 {selected.IsCurrentFate}　文书目标 {selected.IsRequiredTarget}　已知前置 {selected.IsKnownPrerequisite}　特殊处理 {selected.HasKnownSpecialHandling}　矿山地面移动 {UsesUGhamaroGroundTravel(selected)}");
        ImGui.TextWrapped($"任务目标　{selected.Objective}");
        ImGui.TextWrapped($"说明　{selected.Description}");
        ImGui.TextWrapped($"关联对象　敌方 {selected.TaggedEnemies}，友方 {selected.TaggedFriendlies}，交互物件 {selected.TaggedEventObjects}，其他 {selected.TaggedOtherObjects}");
        ImGui.TextWrapped($"关联对象详情　{selected.TaggedActorSummary}");
        ImGui.Text($"触发 NPC 编号　{selected.MotivationNpcId}");
        ImGui.TextWrapped($"触发 NPC 信息　{selected.MotivationNpcSummary}");
        ImGui.Text($"目标 NPC 编号　{selected.ObjectiveNpcId}");
        ImGui.TextWrapped($"目标 NPC 信息　{selected.ObjectiveNpcSummary}");
        ImGui.TextWrapped($"数据表任务物品 {selected.SheetEventItemId} × {selected.SheetEventItemCount}　当前物品 {selected.EventItemId} × {selected.EventItemCount}");
        ImGui.TextWrapped($"所需物品 {selected.RequiredEventItemId} × {selected.RequiredEventItemCount}　交纳物品 {selected.TurnInEventItemId} × {selected.TurnInEventItemCount}");
        ImGui.Text($"目标标记数量　{selected.ObjectiveMarkerCount}");
        ImGui.TextWrapped($"目标标记数据　{selected.ObjectiveMarkerSummary}");

        if (ImGui.Button("复制所选任务的诊断信息"))
            ImGui.SetClipboardText(FormatDiagnostic(selected));
        ImGui.SameLine();
        if (ImGui.Button("复制所有当前任务的诊断信息"))
            ImGui.SetClipboardText(string.Join("\n\n", live.Select(FormatDiagnostic)));

        if (!grinder.Active && !executorBusy && ImGui.Button("执行所选危命任务一次"))
            automation.StartDebugLiveFate(selected.FateId);
    }

    private static bool IsExecutorTerminal(FateAutomationState state)
        => state is FateAutomationState.Idle
            or FateAutomationState.Completed
            or FateAutomationState.Unavailable
            or FateAutomationState.RetryLater
            or FateAutomationState.Failed
            or FateAutomationState.Preempted
            or FateAutomationState.Cancelled;

    private static string FormatDiagnostic(FateRuntimeDiagnostic fate)
        => $"FateId={fate.FateId} Name='{fate.Name}' Territory={fate.TerritoryTypeId} State={fate.State} Progress={fate.Progress}% HandIn={fate.HandInCount} Rule={fate.RuleName}({fate.RuleRaw}) FateRuleEx={fate.FateRuleEx} " +
           $"StartEpoch={fate.StartTimeEpoch} Duration={fate.DurationSeconds}s Remaining={fate.TimeRemainingSeconds}s Bonus={fate.HasBonus} Level={fate.Level}-{fate.MaxLevel} Icon={fate.IconId} MapIcon={fate.MapIconId} " +
           $"Position=({fate.Position.X:F1},{fate.Position.Y:F1},{fate.Position.Z:F1}) Radius={fate.Radius:F1} Distance={(fate.Distance == float.MaxValue ? "?" : $"{fate.Distance:F1}y")} " +
           $"Current={fate.IsCurrentFate} BookTarget={fate.IsRequiredTarget} KnownPrerequisite={fate.IsKnownPrerequisite} KnownSpecialHandling={fate.HasKnownSpecialHandling} UGhamaroGroundTravel={UsesUGhamaroGroundTravel(fate)} " +
           $"TaggedEnemies={fate.TaggedEnemies} TaggedFriendlies={fate.TaggedFriendlies} TaggedEventObjects={fate.TaggedEventObjects} TaggedOther={fate.TaggedOtherObjects} " +
           $"MotivationNpc={fate.MotivationNpcId} MotivationNpcObject=[{fate.MotivationNpcSummary}] ObjectiveNpc={fate.ObjectiveNpcId} ObjectiveNpcObject=[{fate.ObjectiveNpcSummary}] " +
           $"SheetEventItem={fate.SheetEventItemId}x{fate.SheetEventItemCount} EventItem={fate.EventItemId}x{fate.EventItemCount} ReqEventItem={fate.RequiredEventItemId}x{fate.RequiredEventItemCount} TurnInEventItem={fate.TurnInEventItemId}x{fate.TurnInEventItemCount} " +
           $"ObjectiveMarkers={fate.ObjectiveMarkerCount} [{fate.ObjectiveMarkerSummary}] Objective=[{fate.Objective}] Description=[{fate.Description}] TaggedActors=[{fate.TaggedActorSummary}]";

    private static bool UsesUGhamaroGroundTravel(FateRuntimeDiagnostic fate)
        => fate.TerritoryTypeId == OuterLaNosceaTravelPolicy.TerritoryTypeId
            && fate.Position != Vector3.Zero
            && OuterLaNosceaTravelPolicy.IsUGhamaroWorldLocation(fate.Position);

    private static bool MatchesFilter(FateObjectiveDefinition target, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return true;

        var query = value.Trim();
        return target.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || target.ZoneName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || target.FateId.ToString().Contains(query, StringComparison.OrdinalIgnoreCase);
    }
}
