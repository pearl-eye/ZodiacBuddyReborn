using System;
using System.Numerics;

using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility;
using FFXIVClientStructs.FFXIV.Client.Game;
using Dalamud.Bindings.ImGui;
using ZodiacBuddy.BonusLight;

namespace ZodiacBuddy.InformationWindow;

/// <summary>
/// Default information window.
/// </summary>
public abstract class InformationWindow {
    /// <summary>
    /// Initializes a new instance of the <see cref="InformationWindow"/> class.
    /// </summary>
    /// <param name="name">Name of the window.</param>
    protected InformationWindow(string name) {
        this.Name = name;
    }

    /// <summary>
    /// Gets or sets a value indicating whether to show this window.
    /// </summary>
    public bool ShowWindow { get; set; }

    /// <summary>
    /// Gets or sets the mainhand item.
    /// </summary>
    public InventoryItem MainHandItem { get; set; }

    /// <summary>
    /// Gets or sets the offhand item.
    /// </summary>
    public InventoryItem OffhandItem { get; set; }

    private static BonusLightConfiguration BonusConfiguration => Service.Configuration.BonusLight;

    private static InformationWindowConfiguration InfoWindowConfiguration => Service.Configuration.InformationWindow;

    /// <summary>
    /// Gets name of the information window.
    /// </summary>
    private string Name { get; }

    /// <summary>
    /// Draw information window.
    /// </summary>
    public void Draw() {
        if (!this.ShowWindow)
            return;

        var flags = ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoTitleBar;
        if (!InfoWindowConfiguration.ManualSize)
            flags |= ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoScrollbar;

        flags |= InfoWindowConfiguration.ClickThrough
            ? ImGuiWindowFlags.NoInputs
            : ImGuiWindowFlags.None;

        if (InfoWindowConfiguration.ManualSize)
            ImGui.SetNextWindowSizeConstraints(new Vector2(180, 90) * ImGuiHelpers.GlobalScale, new Vector2(float.MaxValue));

        if (ImGui.Begin(this.Name, flags)) {
            ImGui.SetWindowFontScale(1f);
            using var font = Service.Plugin.TextFont?.Push();
            this.DisplayRelicInfo(this.MainHandItem);
            this.DisplayRelicInfo(this.OffhandItem);
            this.DisplayBonusLight();
        }

        ImGui.End();
    }

    /// <summary>
    /// Display information about the specified relic.
    /// </summary>
    /// <param name="item">Relic to display.</param>
    protected abstract void DisplayRelicInfo(InventoryItem item);

    /// <summary>
    /// Determine the size of the progress bar.
    /// </summary>
    /// <param name="relicName">Name of the relic.</param>
    /// <returns>Vector2 of the determined size.</returns>
    protected static Vector2 DetermineProgressSize(string relicName) {
        var width = InfoWindowConfiguration.ProgressAutoSize
            ? Math.Max(ImGui.GetFontSize() * 12f, ImGui.CalcTextSize(relicName).X)
            : InfoWindowConfiguration.ProgressSize * ImGuiHelpers.GlobalScale;
        if (InfoWindowConfiguration.ManualSize)
            width = InfoWindowConfiguration.ProgressAutoSize ? -1f : Math.Min(width, ImGui.GetContentRegionAvail().X);
        return new Vector2(width, ImGui.GetFontSize() * 1.5f);
    }

    private void DisplayBonusLight() {
        if (!BonusConfiguration.DisplayBonusDuty)
            return;

        if (BonusConfiguration.ActiveBonus.Count > 0) {
            ImGui.PushFont(UiBuilder.IconFont);
            ImGui.TextColored(ImGuiColors.DalamudYellow, FontAwesomeIcon.Lightbulb.ToIconString());
            ImGui.PopFont();

            var timeOfDay = DateTime.Now.TimeOfDay;
            var startEvenHour = timeOfDay.Hours % 2 == 0
                ? TimeSpan.FromHours(timeOfDay.Hours)
                : TimeSpan.FromHours(timeOfDay.Hours - 1);
            var startWindowDate = startEvenHour.ToString(@"hh\:mm");
            var endWindowDate = startEvenHour.Add(TimeSpan.FromHours(2)).ToString(@"hh\:mm");
            ImGui.SameLine();
            ImGui.Text($"{startWindowDate} - {endWindowDate}");

            foreach (var territoryId in BonusConfiguration.ActiveBonus) {
                var dutyName = BonusLightDuty.GetValue(territoryId).DutyName
                    .Replace("\u0152", "Oe")
                    .Replace("\u0153", "oe");
                ImGui.TextUnformatted(dutyName);
            }
        }
    }
}
