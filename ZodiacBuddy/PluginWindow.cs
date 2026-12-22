using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;

namespace ZodiacBuddy;

internal abstract class PluginWindow : Window
{
    private readonly Vector2 initialSize;
    private readonly Vector2 minimumSize;

    protected PluginWindow(string title, Vector2 initialSize, Vector2 minimumSize) : base(title)
    {
        this.initialSize = initialSize;
        this.minimumSize = minimumSize;
        SizeCondition = ImGuiCond.FirstUseEver;
        RespectCloseHotkey = true;
    }

    public override void PreDraw()
    {
        // Dalamud applies the global scale to both Size and SizeConstraints.
        var available = ImGui.GetMainViewport().WorkSize * 0.95f / ImGuiHelpers.GlobalScale;
        Size = Vector2.Min(initialSize, available);
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = Vector2.Min(minimumSize, available),
            MaximumSize = available,
        };
    }

    public sealed override void Draw()
    {
        // Clear the old per-window multiplier retained by ImGui across plugin reloads.
        ImGui.SetWindowFontScale(1f);
        using var font = Service.Plugin.TextFont?.Push();
        var em = ImGui.GetFontSize();
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(0.65f, 0.32f) * em);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(0.65f, 0.45f) * em);
        try
        {
            DrawContents();
        }
        finally
        {
            ImGui.PopStyleVar(2);
        }
    }

    protected static void DrawSection(string title)
    {
        ImGui.Spacing();
        ImGui.TextColored(ImGuiColors.DalamudYellow, title);
        ImGui.Separator();
    }

    protected abstract void DrawContents();
}
