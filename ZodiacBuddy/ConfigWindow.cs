using System;
using System.Numerics;

using Dalamud.Game.Text;
using Dalamud.Interface.Colors;
using FFXIVClientStructs.FFXIV.Client.UI;
using Dalamud.Bindings.ImGui;

namespace ZodiacBuddy;

/// <summary>
/// Plugin configuration window.
/// </summary>
internal class ConfigWindow : PluginWindow {
    private static readonly XivChatType[] Channels = Enum.GetValues<XivChatType>();
    private static readonly string[] ChannelNames = Array.ConvertAll(Channels, GetChannelName);

    private static string GetChannelName(XivChatType channel) => channel switch {
        XivChatType.None => "无",
        XivChatType.Debug => "调试",
        XivChatType.Urgent => "紧急消息",
        XivChatType.Notice => "通知",
        XivChatType.Say => "说话",
        XivChatType.Shout => "喊话",
        XivChatType.TellOutgoing => "发送悄悄话",
        XivChatType.TellIncoming => "收到悄悄话",
        XivChatType.Party => "小队",
        XivChatType.Alliance => "团队",
        >= XivChatType.Ls1 and <= XivChatType.Ls8 => $"通讯贝 {(int)channel - (int)XivChatType.Ls1 + 1}",
        XivChatType.FreeCompany => "部队",
        XivChatType.NoviceNetwork => "新人频道",
        XivChatType.CustomEmote => "自定义情感动作",
        XivChatType.StandardEmote => "情感动作",
        XivChatType.Yell => "呼喊",
        XivChatType.CrossParty => "跨服小队",
        XivChatType.PvPTeam => "PvP 战队",
        XivChatType.CrossLinkShell1 => "跨界通讯贝 1",
        >= XivChatType.CrossLinkShell2 and <= XivChatType.CrossLinkShell8 => $"跨界通讯贝 {(int)channel - (int)XivChatType.CrossLinkShell2 + 2}",
        XivChatType.Damage => "伤害",
        XivChatType.Miss => "未命中",
        XivChatType.Action => "技能",
        XivChatType.Item => "物品",
        XivChatType.Healing => "治疗",
        XivChatType.GainBuff => "获得强化效果",
        XivChatType.GainDebuff => "获得弱化效果",
        XivChatType.LoseBuff => "失去强化效果",
        XivChatType.LoseDebuff => "失去弱化效果",
        XivChatType.GlamourNotifications => "投影通知",
        XivChatType.Alarm => "闹钟",
        XivChatType.Echo => "回显（仅自己可见）",
        XivChatType.SystemMessage => "系统消息",
        XivChatType.SystemError => "系统错误",
        XivChatType.GatheringSystemMessage => "采集系统消息",
        XivChatType.ErrorMessage => "错误消息",
        XivChatType.NPCDialogue => "NPC 对话",
        XivChatType.LootNotice => "战利品通知",
        XivChatType.Progress => "进度",
        XivChatType.LootRoll => "战利品分配",
        XivChatType.Crafting => "制作",
        XivChatType.Gathering => "采集",
        XivChatType.NPCDialogueAnnouncements => "NPC 喊话",
        XivChatType.FreeCompanyAnnouncement => "部队公告",
        XivChatType.FreeCompanyLoginLogout => "部队成员上下线",
        XivChatType.RetainerSale => "雇员出售物品",
        XivChatType.PeriodicRecruitmentNotification => "招募提醒",
        XivChatType.Sign => "标记",
        XivChatType.RandomNumber => "随机数",
        XivChatType.NoviceNetworkSystem => "新人频道系统消息",
        XivChatType.Orchestrion => "管弦乐琴",
        XivChatType.PvpTeamAnnouncement => "PvP 战队公告",
        XivChatType.PvpTeamLoginLogout => "PvP 战队成员上下线",
        XivChatType.MessageBook => "留言簿",
        XivChatType.GmTell => "GM 悄悄话",
        XivChatType.GmSay => "GM 说话",
        XivChatType.GmShout => "GM 喊话",
        XivChatType.GmYell => "GM 呼喊",
        XivChatType.GmParty => "GM 小队",
        XivChatType.GmFreeCompany => "GM 部队",
        >= XivChatType.GmLinkshell1 and <= XivChatType.GmLinkshell8 => $"GM 通讯贝 {(int)channel - (int)XivChatType.GmLinkshell1 + 1}",
        XivChatType.GmNoviceNetwork => "GM 新人频道",
        _ => channel.ToString(),
    };

    /// <summary>
    /// Initializes a new instance of the <see cref="ConfigWindow"/> class.
    /// </summary>
    private int pendingTextScale;

    public ConfigWindow() : base("ZodiacBuddy 设置", new(880, 640), new(560, 400)) { }

    public override void OnOpen() => pendingTextScale = Service.Configuration.TextScalePercent;

    /// <inheritdoc/>
    protected override void DrawContents() {
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X * 0.4f);
        ImGui.SliderInt("文字缩放", ref pendingTextScale, 100, 150, "%d%%", ImGuiSliderFlags.AlwaysClamp);
        if (ImGui.IsItemDeactivatedAfterEdit()) {
            Service.Configuration.TextScalePercent = pendingTextScale;
            Service.Configuration.Save();
        }

        ImGui.SameLine();
        if (ImGui.Button("恢复默认##scale")) {
            pendingTextScale = Service.Configuration.TextScalePercent = PluginConfiguration.DefaultTextScalePercent;
            Service.Configuration.Save();
        }

        ImGui.Spacing();
        if (!ImGui.BeginTabBar("##Settings"))
            return;

        if (ImGui.BeginTabItem("常规")) {
            DrawSection("通用设置");
            this.DrawGeneral();
            DrawSection("魂晶武器 · 黄道文书");
            this.DrawAtma();
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("武器信息")) {
            DrawSection("信息窗口");
            this.DrawInterface();
            DrawSection("新星武器");
            this.DrawNovus();
            DrawSection("黄道武器");
            this.DrawBrave();
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("光加成")) {
            DrawSection("副本加成");
            this.DrawBonusLight();
            ImGui.EndTabItem();
        }

        if (Service.Interface.IsDevMenuOpen && ImGui.BeginTabItem("调试")) {
            this.Debug();
            ImGui.EndTabItem();
        }

        ImGui.EndTabBar();
    }

    private void DrawGeneral() {
        var current = Array.IndexOf(Channels, Service.Configuration.ChatType);
        if (current == -1) {
            current = Array.IndexOf(Channels, Service.Configuration.ChatType = XivChatType.Echo);
            Service.Configuration.Save();
        }

        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 13f);
        if (ImGui.Combo("聊天频道", ref current, ChannelNames, ChannelNames.Length)) {
            Service.Configuration.ChatType = Channels[current];
            Service.Configuration.Save();
        }

        ImGui.Spacing();

        if (ImGui.Checkbox("禁用传送", ref Service.Configuration.DisableTeleport)) {
            Service.Configuration.Save();
        }
    }

    private void DrawInterface() {
        var manualSize = Service.Configuration.InformationWindow.ManualSize;
        if (ImGui.Checkbox("手动调整武器信息窗口大小", ref manualSize)) {
            Service.Configuration.InformationWindow.ManualSize = manualSize;
            Service.Configuration.Save();
        }

        var clickThrough = Service.Configuration.InformationWindow.ClickThrough;
        if (ImGui.Checkbox("允许鼠标穿透武器信息窗口", ref clickThrough)) {
            Service.Configuration.InformationWindow.ClickThrough = clickThrough;
            Service.Configuration.Save();
        }

        ImGui.PushItemWidth(ImGui.GetContentRegionAvail().X * 0.4f);
        var progressAutoSize = Service.Configuration.InformationWindow.ProgressAutoSize;
        if (ImGui.Checkbox("自动调整进度条宽度", ref progressAutoSize)) {
            Service.Configuration.InformationWindow.ProgressAutoSize = progressAutoSize;
            Service.Configuration.Save();
        }

        ImGui.BeginDisabled(progressAutoSize);
        var progressSize = Service.Configuration.InformationWindow.ProgressSize;
        if (ImGui.SliderInt("光值进度条宽度", ref progressSize, 80, 500)) {
            Service.Configuration.InformationWindow.ProgressSize = progressSize;
            Service.Configuration.Save();
        }

        ImGui.EndDisabled();

        var progressColor = ImGui.ColorConvertU32ToFloat4(Service.Configuration.InformationWindow.ProgressColor);
        if (ImGui.ColorEdit4("光值进度条颜色", ref progressColor, ImGuiColorEditFlags.DisplayHex | ImGuiColorEditFlags.PickerHueWheel)) {
            Service.Configuration.InformationWindow.ProgressColor = ImGui.ColorConvertFloat4ToU32(progressColor);
            Service.Configuration.Save();
        }

        ImGui.PopItemWidth();
        ImGui.SameLine();
        if (ImGui.Button("重置")) {
            Service.Configuration.InformationWindow.ResetProgressColor();
            Service.Configuration.Save();
        }

        ImGui.Spacing();
    }

    private void DrawBonusLight() {
        string status;
        Vector4 statusColor;
        if (Service.BonusLightManager.LastRequestIsSuccess) {
            status = "正常";
            statusColor = ImGuiColors.HealerGreen;
        }
        else {
            status = "异常";
            statusColor = ImGuiColors.DalamudRed;
        }

        ImGui.Text("光加成信息由玩家共同提供。");
        ImGui.Text("服务器状态");
        ImGui.SameLine();
        ImGui.TextColored(statusColor, status);
        ImGui.Spacing();

        var displayBonusDuty = Service.Configuration.BonusLight.DisplayBonusDuty;
        if (ImGui.Checkbox("在武器信息窗口显示有光加成的副本", ref displayBonusDuty)) {
            Service.Configuration.BonusLight.DisplayBonusDuty = displayBonusDuty;
            Service.Configuration.Save();
        }

        ImGui.Separator();

        var notifyBonusDuty = Service.Configuration.BonusLight.NotifyLightBonusOnlyWhenEquipped;
        if (ImGui.Checkbox("仅在装备对应武器时通知光加成", ref notifyBonusDuty)) {
            Service.Configuration.BonusLight.NotifyLightBonusOnlyWhenEquipped = notifyBonusDuty;
            Service.Configuration.Save();
        }

        var playSound = Service.Configuration.BonusLight.PlaySoundOnLightBonusNotification;
        if (ImGui.Checkbox("收到光加成通知时播放提示音", ref playSound)) {
            Service.Configuration.BonusLight.PlaySoundOnLightBonusNotification = playSound;
            Service.Configuration.Save();
        }

        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X * 0.4f);
        var soundId = Service.Configuration.BonusLight.LightBonusNotificationSound;
        if (ImGui.SliderInt("##LightBonusSound", ref soundId, 1, 16, "<se.%d>")) {
            Service.Configuration.BonusLight.LightBonusNotificationSound = soundId;
            Service.Configuration.Save();
        }

        ImGui.SameLine();
        if (ImGui.Button("试听##LightBonusSound"))
	        UIGlobals.PlayChatSoundEffect((uint)soundId);

        ImGui.Spacing();
    }

    private void DrawAtma() {
        if (ImGui.Button("打开目标追踪"))
            Service.Plugin.TargetWindow.IsOpen = true;
        ImGui.SameLine();
        ImGui.TextDisabled("/ztarget");
        ImGui.TextWrapped("点击黄道文书中的目标可查看进度。也可使用 Sonar 插件追踪大区内的危命任务。");

        var braveEcho = Service.Configuration.BraveEchoTarget;
        if (ImGui.Checkbox("在聊天栏提示文书进度", ref braveEcho)) {
            Service.Configuration.BraveEchoTarget = braveEcho;
            Service.Configuration.Save();
        }

        var braveCopy = Service.Configuration.BraveCopyTarget;
        if (ImGui.Checkbox("自动将目标名称复制到剪贴板", ref braveCopy)) {
            Service.Configuration.BraveCopyTarget = braveCopy;
            Service.Configuration.Save();
        }

        var autoExchange = Service.Configuration.AutoExchangeBraveBook;
        if (ImGui.Checkbox("自动领书与连续换书", ref autoExchange)) {
            Service.Configuration.AutoExchangeBraveBook = autoExchange;
            Service.Configuration.Save();
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("未持有文书或当前文书完成后，自动前往摩杜纳找古·茱萨娜兑换下一卷黄道文书并连续执行，直至全部完成或诗学不足。");
#if DEBUG
        ImGui.Spacing();
        if (ImGui.Button("打开危命任务连刷窗口"))
            Service.Plugin.OpenFateGrinderWindow();
        ImGui.TextDisabled("也可输入 /zgrind 打开。");
        ImGui.Spacing();
        if (ImGui.Button("打开危命任务测试窗口（调试）"))
            Service.Plugin.OpenFateDebugWindow();
        ImGui.TextDisabled("也可输入 /zfate 打开。");
#endif
        ImGui.Spacing();
    }

    private void DrawNovus() {
        var showRelicWindow = Service.Configuration.Novus.DisplayRelicInfo;
        if (ImGui.Checkbox("装备新星武器时显示武器信息", ref showRelicWindow)) {
            Service.Configuration.Novus.DisplayRelicInfo = showRelicWindow;
            Service.Configuration.Save();
        }

        var skipAnimation = Service.Configuration.Novus.DontPlayRelicGlassAnimation;
        if (ImGui.Checkbox("跳过黄道透镜的文字动画", ref skipAnimation)) {
            Service.Configuration.Novus.DontPlayRelicGlassAnimation = skipAnimation;
            Service.Configuration.Save();
        }

        var showNumbers = Service.Configuration.Novus.ShowNumbersInRelicGlass;
        if (ImGui.Checkbox("在黄道透镜中显示光值", ref showNumbers)) {
            Service.Configuration.Novus.ShowNumbersInRelicGlass = showNumbers;
            Service.Configuration.Save();
        }

        ImGui.Spacing();
    }

    private void DrawBrave() {
        var showRelicWindow = Service.Configuration.Brave.DisplayRelicInfo;
        if (ImGui.Checkbox("装备黄道武器时显示武器信息", ref showRelicWindow)) {
            Service.Configuration.Brave.DisplayRelicInfo = showRelicWindow;
            Service.Configuration.Save();
        }

        var skipAnimation = Service.Configuration.Brave.DontPlayRelicMagiciteAnimation;
        if (ImGui.Checkbox("跳过黄道透镜的文字动画##Brave", ref skipAnimation)) {
            Service.Configuration.Brave.DontPlayRelicMagiciteAnimation = skipAnimation;
            Service.Configuration.Save();
        }

        var showNumbers = Service.Configuration.Brave.ShowNumbersInRelicMagicite;
        if (ImGui.Checkbox("在黄道透镜中显示光值##Brave", ref showNumbers)) {
            Service.Configuration.Brave.ShowNumbersInRelicMagicite = showNumbers;
            Service.Configuration.Save();
        }

        ImGui.Spacing();
    }

    private void Debug() {
#if DEBUG
        if (ImGui.Button("打开黄道文书危命任务测试窗口"))
            Service.Plugin.OpenFateDebugWindow();
#endif

        if (ImGui.Button("检查副本区域编号"))
            DebugTools.CheckBonusLightDutyTerritories();
    }
}
