using System;
using Dalamud.Game.Command;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using ZodiacBuddy.BonusLight;
using ZodiacBuddy.Stages.Animus;
using ZodiacBuddy.Stages.Brave;
using ZodiacBuddy.Stages.Novus;
using ECommons;
using ECommons.DalamudServices;

namespace ZodiacBuddy;

/// <summary>
/// Main plugin implementation.
/// </summary>
public sealed class ZodiacBuddyPlugin : IDalamudPlugin {
    private const string Command = "/pzodiac";
    private const string TargetWindowCommand = "/ztarget";
#if DEBUG
    private const string FateDebugCommand = "/zfate";
    private const string LeveDebugCommand = "/zleve";
    private const string FateGrinderCommand = "/zgrind";
#endif

    private readonly NovusManager novusManager;
    private readonly BraveManager braveManager;
    private readonly WindowSystem windowSystem;
    private int appliedTextScale = 100;
    internal IFontHandle? TextFont { get; private set; }
    internal TargetInfoWindow TargetWindow;

    private readonly ConfigWindow configWindow;
    private readonly AnimusManager animus;
    private readonly AnimusAutomationFacade automation;
#if DEBUG
    private readonly FateDebugWindow fateDebugWindow;
    private readonly FateGrinderWindow fateGrinderWindow;
    private readonly FateGrinderMultiPullWindow fateGrinderMultiPullWindow;
    private readonly LeveDebugWindow leveDebugWindow;
#endif
    /// <summary>
    /// Initializes a new instance of the <see cref="ZodiacBuddyPlugin"/> class.
    /// </summary>
    /// <param name="pluginInterface">Dalamud plugin interface.</param>
    public ZodiacBuddyPlugin(IDalamudPluginInterface pluginInterface) {
        pluginInterface.Create<Service>();

        ECommons.ECommonsMain.Init(pluginInterface, this, Module.DalamudReflector);
        Service.Plugin = this;
        Service.Configuration = pluginInterface.GetPluginConfig() as PluginConfiguration ?? new PluginConfiguration();

        this.windowSystem = new WindowSystem("ZodiacBuddy");

        this.windowSystem.AddWindow(this.configWindow = new ConfigWindow());
        Service.Interface.UiBuilder.OpenConfigUi += this.OnOpenConfigUi;

        Service.CommandManager.AddHandler(Command, new CommandInfo(this.OnCommand) {
            HelpMessage = "打开 ZodiacBuddy 设置。",
            ShowInHelp = true,
        });
        Service.CommandManager.AddHandler(TargetWindowCommand, new CommandInfo(OnTargetWindowCommand)
        {
            HelpMessage = "打开 ZodiacBuddy 目标追踪窗口。",
            ShowInHelp = true,
        });

        Service.BonusLightManager = new BonusLightManager();
        this.novusManager = new NovusManager();
        this.braveManager = new BraveManager();
        this.animus = new AnimusManager();
        this.automation = new AnimusAutomationFacade(animus);
        TargetWindow = new TargetInfoWindow(automation);
        windowSystem.AddWindow(TargetWindow);
#if DEBUG
        this.windowSystem.AddWindow(this.fateDebugWindow = new FateDebugWindow(automation));
        Service.CommandManager.AddHandler(FateDebugCommand, new CommandInfo(OnFateDebugCommand)
        {
            HelpMessage = "打开黄道文书危命任务自动化测试窗口。",
            ShowInHelp = true,
        });
        this.windowSystem.AddWindow(this.fateGrinderMultiPullWindow = new FateGrinderMultiPullWindow());
        this.windowSystem.AddWindow(this.fateGrinderWindow = new FateGrinderWindow(automation, fateGrinderMultiPullWindow));
        Service.CommandManager.AddHandler(FateGrinderCommand, new CommandInfo(OnFateGrinderCommand)
        {
            HelpMessage = "打开危命任务连刷窗口。",
            ShowInHelp = true,
        });
        this.windowSystem.AddWindow(this.leveDebugWindow = new LeveDebugWindow(automation));
        Service.CommandManager.AddHandler(LeveDebugCommand, new CommandInfo(OnLeveDebugCommand)
        {
            HelpMessage = "打开黄道文书理符任务测试窗口。可输入 /zleve <理符编号> 指定任务。",
            ShowInHelp = true,
        });
#endif
        AutoDutyIpc.Init();
        RSRIPC.Init();
        BossModIPC.Init();
        UpdateTextFont();
        Service.Interface.UiBuilder.Draw += DrawWindows;
    }

    private void DrawWindows() {
        windowSystem.Draw();
        // Replace the handle only after all windows have popped the previous font.
        if (appliedTextScale != Service.Configuration.TextScalePercent)
            UpdateTextFont();
    }

    private void UpdateTextFont() {
        var percent = Math.Clamp(Service.Configuration.TextScalePercent, 100, 150);
        Service.Configuration.TextScalePercent = percent;
        appliedTextScale = percent;
        TextFont?.Dispose();
        TextFont = null;
        if (percent == 100)
            return;

        var ui = Service.Interface.UiBuilder;
        TextFont = ui.FontAtlas.NewDelegateFontHandle(step => step.OnPreBuild(toolkit => {
            // Rasterize Chinese glyphs at whole physical pixels, including Dalamud's global scale.
            var pixels = MathF.Round(ui.DefaultFontSpec.SizePx * percent / 100f * toolkit.Scale);
            toolkit.AddDalamudDefaultFont(pixels / toolkit.Scale);
        }));
    }

    /// <inheritdoc/>
    public void Dispose() {
        Service.Interface.UiBuilder.Draw -= DrawWindows;
        Svc.Framework.Update -= animus.WaitForBetweenAreasAndExecute;
        animus.Dispose();
        Service.CommandManager.RemoveHandler(Command);
        TargetWindow.Dispose();
        windowSystem.RemoveWindow(TargetWindow);
        Service.CommandManager.RemoveHandler(TargetWindowCommand);
#if DEBUG
        Service.CommandManager.RemoveHandler(FateDebugCommand);
        windowSystem.RemoveWindow(fateDebugWindow);
        Service.CommandManager.RemoveHandler(FateGrinderCommand);
        windowSystem.RemoveWindow(fateGrinderWindow);
        windowSystem.RemoveWindow(fateGrinderMultiPullWindow);
        Service.CommandManager.RemoveHandler(LeveDebugCommand);
        windowSystem.RemoveWindow(leveDebugWindow);
#endif
        Service.Interface.UiBuilder.OpenConfigUi -= this.OnOpenConfigUi;

        this.novusManager.Dispose();
        this.braveManager.Dispose();
        TextFont?.Dispose();
        Service.BonusLightManager.Dispose();
        ECommons.ECommonsMain.Dispose();
    }
#if DEBUG
    internal void OpenFateGrinderWindow()
        => fateGrinderWindow.IsOpen = true;

    internal void OpenFateDebugWindow()
        => fateDebugWindow.IsOpen = true;

    private void OnFateDebugCommand(string command, string arguments)
        => fateDebugWindow.IsOpen = true;

    private void OnLeveDebugCommand(string command, string arguments)
    {
        if (uint.TryParse(arguments.Trim(), out var leveId))
            leveDebugWindow.SelectLeve(leveId);
        leveDebugWindow.IsOpen = true;
    }

    private void OnFateGrinderCommand(string command, string arguments)
        => fateGrinderWindow.IsOpen = true;
#endif

    private void OnTargetWindowCommand(string command, string arguments)
    {
        TargetWindow.IsOpen = true;
    }
    /// <summary>
    /// Print a message.
    /// </summary>
    /// <param name="message">Message to send.</param>
    public void PrintMessage(SeString message) {
        var sb = new SeStringBuilder()
            .AddUiForeground("[ZodiacBuddyReborn] ", 45)
            .Append(message);

        Service.ChatGui.Print(new XivChatEntry {
            Type = Service.Configuration.ChatType,
            Message = sb.BuiltString,
        });
    }

    public void PrintStepProgress(string message)
    {
        if (Service.Configuration.BraveEchoTarget)
            PrintMessage(message);
    }

    public void PrintStepProgress(SeString message)
    {
        if (Service.Configuration.BraveEchoTarget)
            PrintMessage(message);
    }

    /// <summary>
    /// Print an error message.
    /// </summary>
    /// <param name="message">Message to send.</param>
    public static void PrintError(string message)
        => Service.ChatGui.PrintError($"[ZodiacBuddyReborn] {message}");
    private void OnOpenConfigUi()
        => this.configWindow.IsOpen = true;

    private void OnCommand(string command, string arguments)
        => this.configWindow.IsOpen = true;
}
