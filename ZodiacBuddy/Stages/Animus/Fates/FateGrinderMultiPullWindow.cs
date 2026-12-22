using Dalamud.Bindings.ImGui;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ZodiacBuddy.Systems.Fates;

namespace ZodiacBuddy.Stages.Animus;

internal sealed class FateGrinderMultiPullWindow : PluginWindow
{
    private readonly Dictionary<uint, string> jobNames;

    internal FateGrinderMultiPullWindow() : base("ZodiacBuddy 拉怪设置", new(610, 650), new(470, 400))
    {
        var jobs = Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>();
        jobNames = FateGrinderMultiPullProfiles.Jobs.ToDictionary(
            job => job.ClassJobId,
            job => jobs.TryGetRow(job.ClassJobId, out var row) ? row.Name.ExtractText() : job.Abbreviation);
    }

    protected override void DrawContents()
    {
        var config = Service.Configuration.FateGrinder;

        ImGui.Text("近距离拉怪设置");
        ImGui.TextWrapped("由 RSR 选敌并使用技能，ZBR 只控制短距离拉怪移动。");
        ImGui.Spacing();

        var radius = config.MultiPullRadius;
        ImGui.SetNextItemWidth(8f * ImGui.GetFontSize());
        if (ImGui.InputInt("拉怪半径（米）", ref radius, 1, 2))
        {
            config.MultiPullRadius = Math.Clamp(radius, FateGrinderMultiPullProfiles.MinimumPullRadius, FateGrinderMultiPullProfiles.MaximumPullRadius);
            Service.Configuration.Save();
        }

        var hpFloor = config.MultiPullHpFloorPercent;
        ImGui.SetNextItemWidth(8f * ImGui.GetFontSize());
        if (ImGui.InputInt("停止拉怪的生命值下限（%）", ref hpFloor, 5, 10))
        {
            config.MultiPullHpFloorPercent = Math.Clamp(hpFloor, FateGrinderMultiPullProfiles.MinimumHpFloorPercent, FateGrinderMultiPullProfiles.MaximumHpFloorPercent);
            Service.Configuration.Save();
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Text("各职业的目标拉怪数量");

        if (ImGui.BeginChild("MultiPullJobs", new Vector2(0f, -ImGui.GetFrameHeightWithSpacing()), true))
        {
            FateGrinderCombatRole? currentRole = null;
            foreach (var job in FateGrinderMultiPullProfiles.Jobs)
            {
                if (currentRole != job.Role)
                {
                    currentRole = job.Role;
                    ImGui.Spacing();
                    ImGui.Text(job.Role switch
                    {
                        FateGrinderCombatRole.Tank => "防护职业",
                        FateGrinderCombatRole.Healer => "治疗职业",
                        FateGrinderCombatRole.Melee => "近战职业",
                        FateGrinderCombatRole.PhysicalRanged => "远程物理职业",
                        FateGrinderCombatRole.Caster => "远程魔法职业",
                        FateGrinderCombatRole.Limited => "特殊职业",
                        _ => job.Role.ToString(),
                    });
                }

                ImGui.PushID((int)job.ClassJobId);
                ImGui.TextUnformatted(jobNames[job.ClassJobId]);
                ImGui.SameLine(5f * ImGui.GetFontSize());
                var pack = FateGrinderMultiPullProfiles.GetPackSize(config, job.ClassJobId);
                ImGui.SetNextItemWidth(8f * ImGui.GetFontSize());
                if (ImGui.InputInt("##PackSize", ref pack, 1, 1))
                {
                    FateGrinderMultiPullProfiles.SetPackSize(config, job.ClassJobId, pack);
                    Service.Configuration.Save();
                }
                ImGui.SameLine();
                ImGui.TextDisabled($"默认 {job.DefaultPackSize}");
                ImGui.PopID();
            }
        }
        ImGui.EndChild();

        ImGui.Spacing();
        if (ImGui.Button("重置拉怪设置"))
        {
            config.ResetMultiPullDefaults();
            Service.Configuration.Save();
        }
    }
}
