using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using System.Numerics;
using ZodiacBuddy.Stages.Animus;
using ZodiacBuddy.Systems.Leves;

namespace ZodiacBuddy;

internal sealed class TargetInfoWindow : PluginWindow
{
    private const byte MonsterObjectiveRequiredProgress = 3;
    private readonly AnimusAutomationFacade automation;

    internal TargetInfoWindow(AnimusAutomationFacade automation) : base("ZodiacBuddy 目标追踪", new(480, 330), new(360, 220))
    {
        this.automation = automation;
        IsOpen = Service.Configuration.TargetInfoWindowWasOpen;
    }

    public override void OnOpen()
    {
        Service.Configuration.TargetInfoWindowWasOpen = true;
        Service.Configuration.Save();
    }

    public override void OnClose()
    {
        Service.Configuration.TargetInfoWindowWasOpen = false;
        Service.Configuration.Save();
    }

    public void Dispose()
    {
        Service.Configuration.TargetInfoWindowWasOpen = IsOpen;
        Service.Configuration.Save();
    }

    protected override void DrawContents()
    {
        var atmaEnabled = Service.Configuration.IsAtmaManagerEnabled;
        if (ImGui.Checkbox("启用黄道文书助手", ref atmaEnabled))
        {
            Service.Configuration.IsAtmaManagerEnabled = atmaEnabled;
            Service.Configuration.Save();
        }

        var autoExchange = Service.Configuration.AutoExchangeBraveBook;
        if (ImGui.Checkbox("自动领书与连续换书", ref autoExchange))
        {
            Service.Configuration.AutoExchangeBraveBook = autoExchange;
            Service.Configuration.Save();
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("未持有文书或当前文书完成后，自动前往摩杜纳找古·茱萨娜兑换下一卷黄道文书并连续执行，直至全部完成或诗学不足。");

        var bookAutomation = automation.GetBookAutomationSnapshot();
        var enemyAutomation = automation.GetEnemyAutomationSnapshot();
        var leveAutomation = automation.GetLeveAutomationSnapshot();
        var running = bookAutomation.State == BookAutomationState.Running;
        var buttonSize = new Vector2(-1f, ImGui.GetFrameHeight() * 1.25f);
        if (ImGui.Button(running ? "停止执行文书" : "自动执行文书", buttonSize))
        {
            if (running)
                automation.CancelBookAutomation();
            else
                automation.StartBookAutomation();
        }

        ImGui.Spacing();
        if (bookAutomation.State != BookAutomationState.Idle)
        {
            DrawBookAutomationSummary(bookAutomation, enemyAutomation);
            return;
        }

        DrawSection("当前目标");

        if (IsLeveAutomationActive(leveAutomation.State))
        {
            var leveLabel = !string.IsNullOrWhiteSpace(leveAutomation.TargetName)
                ? leveAutomation.TargetName
                : $"理符编号 {leveAutomation.LeveId}";
            ImGui.TextWrapped($"理符任务 - {leveLabel}");
            if (!string.IsNullOrWhiteSpace(leveAutomation.Status))
                ImGui.TextWrapped($"当前操作　{leveAutomation.Status}");
            return;
        }

        if (enemyAutomation.State == EnemyAutomationState.Idle || string.IsNullOrWhiteSpace(enemyAutomation.TargetName))
        {
            ImGui.TextWrapped("尚未选择目标。点击黄道文书中的目标即可开始追踪。");
            return;
        }

        ImGui.TextWrapped($"讨伐 - {enemyAutomation.TargetName}");
        DrawMonsterProgress(enemyAutomation);
        DrawNavigationStatus(enemyAutomation.NavigationState);
    }

    private static void DrawBookAutomationSummary(BookAutomationSnapshot bookAutomation, EnemyAutomationSnapshot enemyAutomation)
    {
        DrawSection(bookAutomation.BookName);
        if (bookAutomation.TotalObjectives > 0)
        {
            var progress = (float)bookAutomation.CompletedObjectives / bookAutomation.TotalObjectives;
            ImGui.ProgressBar(progress, new Vector2(-1f, ImGui.GetFrameHeight()),
                $"总进度　{bookAutomation.CompletedObjectives} / {bookAutomation.TotalObjectives}");
        }

        if (!string.IsNullOrWhiteSpace(bookAutomation.CurrentObjective))
        {
            ImGui.TextWrapped($"当前目标　{bookAutomation.CurrentObjective}");

            if (bookAutomation.CurrentObjectiveKind == BookObjectiveKind.Enemy)
            {
                DrawMonsterProgress(enemyAutomation);
                DrawNavigationStatus(enemyAutomation.NavigationState);
            }
            else if (bookAutomation.State == BookAutomationState.Running && !string.IsNullOrWhiteSpace(bookAutomation.Status))
            {
                ImGui.TextWrapped($"当前操作　{bookAutomation.Status}");
            }
        }
        else if (!string.IsNullOrWhiteSpace(bookAutomation.Status))
        {
            ImGui.TextWrapped($"状态　{bookAutomation.Status}");
        }
    }

    private static void DrawMonsterProgress(EnemyAutomationSnapshot enemyAutomation)
    {
        if (enemyAutomation.BookProgress is not byte bookProgress)
            return;

        var complete = bookProgress >= MonsterObjectiveRequiredProgress;
        var bookColor = complete ? ImGuiColors.HealerGreen : ImGui.GetStyle().Colors[(int)ImGuiCol.Text];
        ImGui.TextColored(bookColor, complete ? "讨伐进度　已完成" : $"讨伐进度　{bookProgress} / {MonsterObjectiveRequiredProgress}");

        if (enemyAutomation.PendingCredits > 0 && enemyAutomation.WaitingForBookCredit)
            ImGui.Text($"等待文书记录的击杀数　{enemyAutomation.PendingCredits}");
    }

    private static bool IsLeveAutomationActive(LeveAutomationState state)
        => state is not (LeveAutomationState.Idle
            or LeveAutomationState.Complete
            or LeveAutomationState.Unavailable
            or LeveAutomationState.Failed);

    private static void DrawNavigationStatus(EnemyNavigationDisplayState navigationState)
    {
        var (status, color) = navigationState switch
        {
            EnemyNavigationDisplayState.NavmeshNotReady => ("导航网格尚未就绪", ImGuiColors.DalamudRed),
            EnemyNavigationDisplayState.GeneratingPath => ("正在生成路线…", ImGuiColors.DalamudYellow),
            EnemyNavigationDisplayState.Pathing => ("正在移动", ImGuiColors.HealerGreen),
            _ => (null, default(Vector4)),
        };

        if (status != null)
            ImGui.TextColored(color, $"导航　{status}");
    }
}
