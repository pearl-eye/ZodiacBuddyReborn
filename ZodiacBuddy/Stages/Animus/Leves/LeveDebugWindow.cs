using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Memory;
using ECommons;
using ECommons.DalamudServices;
using ECommons.GameHelpers;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using System;
using System.Linq;
using System.Numerics;
using ZodiacBuddy.Stages.Animus.Data;
using FFXIVGameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using GameRelicNote = FFXIVClientStructs.FFXIV.Client.Game.UI.RelicNote;
using ValueType = FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType;
using ZodiacBuddy.Systems.Fates;
using ZodiacBuddy.Systems.Leves;

namespace ZodiacBuddy.Stages.Animus;

internal sealed unsafe class LeveDebugWindow : PluginWindow
{
    private readonly AnimusAutomationFacade automation;
    private const uint LeveMarkerIconId = 60492;
    private const uint LeveEnemyNameplateIconId = 71244;
    private string filter = string.Empty;
    private uint selectedLeveId;

    internal LeveDebugWindow(AnimusAutomationFacade automation) : base("ZodiacBuddy 理符任务测试", new(1050, 810), new(600, 400))
    {
        this.automation = automation;
    }

    internal void SelectLeve(uint leveId)
    {
        if (automation.GetDebugLeveTargets().Any(target => target.LeveId == leveId))
            selectedLeveId = leveId;
    }

    protected override void DrawContents()
    {
        ImGui.TextWrapped("选择文书中的理符任务，前往对应的理符发行人处。接取、开始任务和进入战斗时，可在下方查看实时诊断信息。");
        ImGui.Spacing();

        ImGui.SetNextItemWidth(-1f);
        ImGui.InputTextWithHint("##LeveFilter", "按任务名、发行人、区域或编号筛选", ref filter, 128);
        ImGui.Spacing();

        var targets = automation.GetDebugLeveTargets()
            .Where(target => MatchesFilter(target, filter))
            .ToArray();

        if (ImGui.BeginChild("LeveList", new Vector2(0f, 7f * ImGui.GetTextLineHeightWithSpacing()), true))
        {
            foreach (var target in targets)
            {
                var label = $"{target.Name}  [{target.LeveId}]  -  {target.Issuer}  -  {target.ZoneName}";
                if (ImGui.Selectable(label, selectedLeveId == target.LeveId))
                    selectedLeveId = target.LeveId;
            }
        }
        ImGui.EndChild();

        var selected = automation.GetDebugLeveTargets().FirstOrDefault(target => target.LeveId == selectedLeveId);
        if (selected.LeveId == 0)
        {
            ImGui.TextDisabled("请在上方选择一个文书理符任务。");
            return;
        }

        ImGui.Text($"已选择 {selected.Name}（{selected.LeveId}）");
        ImGui.Text($"发行人 {selected.Issuer}　区域 {selected.ZoneName}");
        ImGui.Text($"对应文书中的目标索引　{selected.LeveSlot}");
        ImGui.Text($"执行方式　{LeveExecutionProfiles.GetName(selected.LeveId)}");

        if (ImGui.Button("前往所选发行人处"))
            automation.StartDebugLeveTravel(selected.LeveId);
        ImGui.SameLine();
        if (ImGui.Button("在地图上标记发行人"))
            Service.GameGui.OpenMapWithMapLink(selected.Position);
        ImGui.SameLine();
        if (ImGui.Button("将诊断信息写入日志"))
            DumpDiagnostics(selected);

        var automationSnapshot = automation.GetLeveAutomationSnapshot();
        if (LeveExecutionProfiles.TryGet(selected.LeveId, out _))
        {
            if (ImGui.Button($"测试自动执行{LeveExecutionProfiles.GetName(selected.LeveId)}"))
                automation.StartDebugLeveAutomation(selected.LeveId);
            ImGui.SameLine();
            if (automationSnapshot.State is not (LeveAutomationState.Idle or LeveAutomationState.Complete or LeveAutomationState.Failed)
                && ImGui.Button("取消自动化测试"))
                automation.CancelDebugLeveAutomation();
        }

        if (automationSnapshot.State != LeveAutomationState.Idle)
        {
            ImGui.TextWrapped($"执行状态 {automationSnapshot.State.DisplayName()}　理符编号 {automationSnapshot.LeveId}　已检查标记 {automationSnapshot.VisitedMarkers}　目标 {automationSnapshot.CombatTargetId}　控制 RSR {automationSnapshot.RsrOwned}");
            ImGui.TextWrapped(automationSnapshot.Status);
        }

        ImGui.Separator();
        DrawRunState(selected);
        DrawBookState(selected);
        DrawAcceptedLeves(selected);
        DrawIssuerObjects(selected);
        DrawVendorMenu();
        DrawVendorOfferings(selected);
        DrawJournalState();
        DrawYesNoState();
        DrawLeveMarkers(selected);
        DrawLeveEnemies(selected);
    }

    private static void DrawRunState(LeveObjectiveDefinition selected)
    {
        if (!ImGui.CollapsingHeader("角色与理符状态", ImGuiTreeNodeFlags.DefaultOpen))
            return;

        var player = Player.Object;
        ImGui.TextWrapped($"区域 {Svc.ClientState.TerritoryType}　任务中 {Svc.Condition[ConditionFlag.BoundByDuty]}　导航就绪 {VNavmesh.Nav.IsReady()}　寻路中 {VNavmesh.Path.IsRunning()}");
        if (player != null)
            ImGui.TextWrapped($"角色坐标（{player.Position.X:F1}, {player.Position.Y:F1}, {player.Position.Z:F1}）　所选发行人的标记区域 {selected.Position.TerritoryType.RowId}");

        var questManager = QuestManager.Instance();
        if (questManager != null)
            ImGui.Text($"剩余理符限额　{questManager->NumLeveAllowances}");
    }

    private static void DrawBookState(LeveObjectiveDefinition selected)
    {
        if (!ImGui.CollapsingHeader("黄道文书状态", ImGuiTreeNodeFlags.DefaultOpen))
            return;

        var relicNote = GameRelicNote.Instance();
        if (relicNote == null)
        {
            ImGui.TextDisabled("无法读取黄道文书。");
            return;
        }

        ImGui.Text($"当前文书编号　{relicNote->RelicNoteId}");
        if (!BraveBook.TryGetLeveTarget(relicNote->RelicNoteId, selected.LeveId, out var currentBookTarget))
        {
            ImGui.TextDisabled("当前文书不包含所选理符任务。");
            return;
        }

        ImGui.TextWrapped($"当前文书目标索引 {currentBookTarget.LeveSlot}　已计入文书 {relicNote->IsLeveComplete(currentBookTarget.LeveSlot)}");
    }

    private static void DrawAcceptedLeves(LeveObjectiveDefinition selected)
    {
        if (!ImGui.CollapsingHeader("已接取的理符任务", ImGuiTreeNodeFlags.DefaultOpen))
            return;

        var questManager = QuestManager.Instance();
        if (questManager == null)
        {
            ImGui.TextDisabled("无法读取任务管理器。");
            return;
        }

        var accepted = questManager->LeveQuests.ToArray();
        var any = false;
        foreach (var leve in accepted)
        {
            if (leve.LeveId == 0)
                continue;

            any = true;
            var marker = leve.LeveId == selected.LeveId ? "  <已选择>" : string.Empty;
            ImGui.TextWrapped($"理符编号 {leve.LeveId}　进度 {leve.Sequence}　标记 {leve.Flags}　完成职业 {leve.ClearClass}{marker}");
        }

        if (!any)
            ImGui.TextDisabled("没有已接取的理符任务。");
    }

    private static void DrawIssuerObjects(LeveObjectiveDefinition selected)
    {
        if (!ImGui.CollapsingHeader("理符发行人", ImGuiTreeNodeFlags.DefaultOpen))
            return;

        var issuerName = BraveLeveCatalog.ResolveIssuerName(selected);
        var player = Player.Object;
        var found = false;
        foreach (var obj in Svc.Objects)
        {
            var matches = (selected.IssuerBaseId != 0 && obj.BaseId == selected.IssuerBaseId)
                || (!string.IsNullOrEmpty(issuerName) && obj.Name.TextValue.Equals(issuerName, StringComparison.OrdinalIgnoreCase));
            if (!matches)
                continue;

            found = true;
            var baseId = obj.Address == nint.Zero ? 0u : ((FFXIVGameObject*)obj.Address)->BaseId;
            var distance = player == null ? -1f : Vector3.Distance(player.Position, obj.Position);
            ImGui.TextWrapped($"{obj.Name.TextValue}　对象 {obj.GameObjectId}　实体 {obj.EntityId}　基础编号 {baseId}　可选中 {obj.IsTargetable}　距离 {distance:F1}　坐标（{obj.Position.X:F1}, {obj.Position.Y:F1}, {obj.Position.Z:F1}）");
        }

        if (!found)
            ImGui.TextDisabled($"未找到“{issuerName}”（基础编号 {selected.IssuerBaseId}）。");
    }

    private static void DrawVendorMenu()
    {
        if (!ImGui.CollapsingHeader("理符发行人菜单（SelectString）", ImGuiTreeNodeFlags.DefaultOpen))
            return;

        if (!GenericHelpers.TryGetAddonByName<AtkUnitBase>("SelectString", out var addon) || addon == null || !GenericHelpers.IsAddonReady(addon))
        {
            ImGui.TextDisabled("尚未打开选项菜单（SelectString）。");
            return;
        }

        var master = new AddonMaster.SelectString(addon);
        var index = 0;
        foreach (var entry in master.Entries)
            ImGui.Text($"[{index++}] '{entry.Text}'");
    }

    private static void DrawVendorOfferings(LeveObjectiveDefinition selected)
    {
        if (!ImGui.CollapsingHeader("可接取的理符任务（GuildLeve）", ImGuiTreeNodeFlags.DefaultOpen))
            return;

        if (!GenericHelpers.TryGetAddonByName<AtkUnitBase>("GuildLeve", out var addon) || addon == null || !GenericHelpers.IsAddonReady(addon))
        {
            ImGui.TextDisabled("尚未打开理符任务窗口（GuildLeve）。");
            return;
        }

        var count = addon->AtkValues[25].UInt;
        ImGui.Text($"当前可见任务数　{count}");
        for (var i = 0; i < count; i++)
        {
            var nameValue = addon->AtkValues[626 + i * 2];
            var levelValue = addon->AtkValues[627 + i * 2];
            if (!IsStringValue(nameValue.Type))
                break;

            var name = MemoryHelper.ReadSeStringNullTerminated((nint)nameValue.String.Value).GetText();
            var level = IsStringValue(levelValue.Type)
                ? MemoryHelper.ReadSeStringNullTerminated((nint)levelValue.String.Value).GetText()
                : string.Empty;
            var leveId = ResolveLeveId(name);
            var marker = leveId == selected.LeveId ? "  <已选择>" : string.Empty;
            ImGui.Text($"[{i}] 理符编号 {leveId}　等级 {level}　名称 {name}{marker}");
        }
    }

    private static void DrawJournalState()
    {
        if (!ImGui.CollapsingHeader("任务详情（JournalDetail）"))
            return;

        if (!GenericHelpers.TryGetAddonByName<AtkUnitBase>("JournalDetail", out var addon) || addon == null || !GenericHelpers.IsAddonReady(addon))
        {
            ImGui.TextDisabled("尚未打开任务详情（JournalDetail）。");
            return;
        }

        var master = new AddonMaster.JournalDetail(addon);
        ImGui.Text($"可以开始任务　{master.CanInitiate}");
    }

    private static void DrawYesNoState()
    {
        if (!ImGui.CollapsingHeader("确认窗口（SelectYesno）"))
            return;

        if (!GenericHelpers.TryGetAddonByName<AtkUnitBase>("SelectYesno", out var addon) || addon == null || !GenericHelpers.IsAddonReady(addon))
        {
            ImGui.TextDisabled("尚未打开确认窗口（SelectYesno）。");
            return;
        }

        var master = new AddonMaster.SelectYesno(addon);
        ImGui.TextWrapped($"提示内容　{master.Text}");
        ImGui.Text($"可见按钮　{master.ButtonsVisible}");
    }

    private static void DrawLeveMarkers(LeveObjectiveDefinition selected)
    {
        if (!ImGui.CollapsingHeader("理符地图标记（60492）"))
            return;

        var hud = AgentHUD.Instance();
        var player = Player.Object;
        if (hud == null)
        {
            ImGui.TextDisabled("无法读取 AgentHUD。");
            return;
        }

        var found = false;
        foreach (var marker in hud->MapMarkers)
        {
            if (marker.IconId != LeveMarkerIconId)
                continue;

            found = true;
            var tooltip = marker.TooltipString == null ? string.Empty : marker.TooltipString->ToString();
            var distance = player == null
                ? -1f
                : Vector3.Distance(player.Position, new Vector3(marker.Position.X, marker.Position.Y, marker.Position.Z));
            var exact = tooltip.Equals(selected.Name, StringComparison.OrdinalIgnoreCase) ? "  <名称匹配>" : string.Empty;
            ImGui.TextWrapped($"提示 {tooltip}　半径 {marker.Radius:F1}　距离 {distance:F1}　坐标（{marker.Position.X:F1}, {marker.Position.Y:F1}, {marker.Position.Z:F1}）{exact}");
        }

        if (!found)
            ImGui.TextDisabled("AgentHUD 当前没有理符任务标记。");
    }

    private static void DrawLeveEnemies(LeveObjectiveDefinition selected)
    {
        if (!ImGui.CollapsingHeader("理符任务目标与相关对象"))
            return;

        var player = Player.Object;
        var names = GetProfileObjectNames(selected.LeveId);
        var uiState = UIState.Instance();
        Director* activeDirector = uiState == null ? null : uiState->DirectorTodo.Director;
        if (activeDirector != null)
        {
            var directorEventId = activeDirector->Info.EventId;
            ImGui.TextWrapped($"当前任务　理符编号 {activeDirector->ContentId}　事件 0x{directorEventId.Id:X8}　条目 {directorEventId.EntryId}　内容 0x{(ushort)directorEventId.ContentId:X4}　已选择 {activeDirector->ContentId == selected.LeveId}");
        }
        else
        {
            ImGui.TextDisabled("当前没有活动的 DirectorTodo。");
        }

        var found = false;
        foreach (var obj in Svc.Objects)
        {
            var expectedName = MatchesProfileObject(obj, selected.LeveId, names);
            if (obj is IBattleNpc npc)
            {
                var director = IsLeveDirectorObject(npc);
                var icon = FateTargeting.GetNameplateIconId(npc);
                if (!director && icon != LeveEnemyNameplateIconId && !expectedName)
                    continue;

                found = true;
                var distance = player == null ? -1f : Vector3.Distance(player.Position, npc.Position);
                var npcEventId = npc.Address == nint.Zero ? default : ((FFXIVGameObject*)npc.Address)->EventId;
                var npcOwnedByActiveDirector = activeDirector != null && npc.Address != nint.Zero && (npcEventId == activeDirector->Info.EventId || ((FFXIVGameObject*)npc.Address)->EventHandler == (FFXIVClientStructs.FFXIV.Client.Game.Event.EventHandler*)activeDirector);
                ImGui.TextWrapped($"{npc.Name.TextValue}: 编号={npc.GameObjectId} 基础编号={npc.BaseId} 名称编号={npc.NameId} 图标={icon} 事件编号=0x{npcEventId.Id:X8} 条目={npcEventId.EntryId} 事件内容=0x{(ushort)npcEventId.ContentId:X4} 属于当前任务={npcOwnedByActiveDirector} 生命值={npc.CurrentHp}/{npc.MaxHp} 可选中={npc.IsTargetable} 死亡={npc.IsDead} 敌对={FateTargeting.IsHostileEnemy(npc)} 类型={npc.BattleNpcKind} 距离={distance:F1} 目标编号={npc.TargetObjectId}{(expectedName ? "  <配置匹配>" : string.Empty)}");
                continue;
            }

            if (!expectedName)
                continue;
            found = true;
            var objectDistance = player == null ? -1f : Vector3.Distance(player.Position, obj.Position);
            var objectEventId = obj.Address == nint.Zero ? default : ((FFXIVGameObject*)obj.Address)->EventId;
            var objectOwnedByActiveDirector = activeDirector != null && obj.Address != nint.Zero && (objectEventId == activeDirector->Info.EventId || ((FFXIVGameObject*)obj.Address)->EventHandler == (FFXIVClientStructs.FFXIV.Client.Game.Event.EventHandler*)activeDirector);
            ImGui.TextWrapped($"{obj.Name.TextValue}: 类型={obj.ObjectKind} 编号={obj.GameObjectId} 事件编号=0x{objectEventId.Id:X8} 条目={objectEventId.EntryId} 事件内容=0x{(ushort)objectEventId.ContentId:X4} 属于当前任务={objectOwnedByActiveDirector} 可选中={obj.IsTargetable} 距离={objectDistance:F1} 位置=({obj.Position.X:F1}, {obj.Position.Y:F1}, {obj.Position.Z:F1})  <配置匹配>");
        }

        if (!found)
            ImGui.TextDisabled("未发现关联任务、带有 71244 标记或名称匹配的对象。");
    }

    private void DumpDiagnostics(LeveObjectiveDefinition selected)
    {
        var questManager = QuestManager.Instance();
        var allowances = questManager == null ? -1 : questManager->NumLeveAllowances;
        Service.PluginLog.Debug($"[ZodiacBuddy/LEVE] Snapshot selectedId={selected.LeveId} name='{selected.Name}' issuer='{selected.Issuer}' zone='{selected.ZoneName}' territory={Svc.ClientState.TerritoryType} allowances={allowances} boundByDuty={Svc.Condition[ConditionFlag.BoundByDuty]}.");

        var uiState = UIState.Instance();
        Director* activeDirector = uiState == null ? null : uiState->DirectorTodo.Director;
        if (activeDirector != null)
        {
            var directorEventId = activeDirector->Info.EventId;
            Service.PluginLog.Debug($"[ZodiacBuddy/LEVE] Active director contentId={activeDirector->ContentId} eventId=0x{directorEventId.Id:X8} entry={directorEventId.EntryId} eventContent=0x{(ushort)directorEventId.ContentId:X4} selected={activeDirector->ContentId == selected.LeveId}.");
        }

        if (questManager != null)
        {
            foreach (var leve in questManager->LeveQuests.ToArray())
            {
                if (leve.LeveId != 0)
                    Service.PluginLog.Debug($"[ZodiacBuddy/LEVE] Accepted leveId={leve.LeveId} sequence={leve.Sequence} flags={leve.Flags} clearClass={leve.ClearClass} selected={leve.LeveId == selected.LeveId}.");
            }
        }

        var relicNote = GameRelicNote.Instance();
        if (relicNote != null && BraveBook.TryGetLeveTarget(relicNote->RelicNoteId, selected.LeveId, out var currentBookTarget))
            Service.PluginLog.Debug($"[ZodiacBuddy/LEVE] Book relicNoteId={relicNote->RelicNoteId} selectedLeveId={selected.LeveId} slot={currentBookTarget.LeveSlot} complete={relicNote->IsLeveComplete(currentBookTarget.LeveSlot)}.");

        var issuerName = BraveLeveCatalog.ResolveIssuerName(selected);
        var profileNames = GetProfileObjectNames(selected.LeveId);
        var player = Player.Object;
        foreach (var obj in Svc.Objects)
        {
            var matchesIssuer = (selected.IssuerBaseId != 0 && obj.BaseId == selected.IssuerBaseId)
                || (!string.IsNullOrEmpty(issuerName) && obj.Name.TextValue.Equals(issuerName, StringComparison.OrdinalIgnoreCase));
            if (matchesIssuer)
            {
                var baseId = obj.Address == nint.Zero ? 0u : ((FFXIVGameObject*)obj.Address)->BaseId;
                var distance = player == null ? -1f : Vector3.Distance(player.Position, obj.Position);
                Service.PluginLog.Debug($"[ZodiacBuddy/LEVE] Issuer object name='{obj.Name.TextValue}' gameObjectId={obj.GameObjectId} entityId={obj.EntityId} baseId={baseId} targetable={obj.IsTargetable} distance={distance:F1} position={obj.Position}.");
            }

            var matchesProfile = MatchesProfileObject(obj, selected.LeveId, profileNames);
            if (obj is IBattleNpc npc && (FateTargeting.GetNameplateIconId(npc) == LeveEnemyNameplateIconId || IsLeveDirectorObject(npc) || matchesProfile))
            {
                var distance = player == null ? -1f : Vector3.Distance(player.Position, npc.Position);
                var npcEventId = npc.Address == nint.Zero ? default : ((FFXIVGameObject*)npc.Address)->EventId;
                var npcOwnedByActiveDirector = activeDirector != null && npc.Address != nint.Zero && (npcEventId == activeDirector->Info.EventId || ((FFXIVGameObject*)npc.Address)->EventHandler == (FFXIVClientStructs.FFXIV.Client.Game.Event.EventHandler*)activeDirector);
                Service.PluginLog.Debug($"[ZodiacBuddy/LEVE] Objective actor name='{npc.Name.TextValue}' id={npc.GameObjectId} baseId={npc.BaseId} nameId={npc.NameId} icon={FateTargeting.GetNameplateIconId(npc)} eventId=0x{npcEventId.Id:X8} entry={npcEventId.EntryId} eventContent=0x{(ushort)npcEventId.ContentId:X4} activeDirector={npcOwnedByActiveDirector} hp={npc.CurrentHp}/{npc.MaxHp} targetable={npc.IsTargetable} dead={npc.IsDead} hostile={FateTargeting.IsHostileEnemy(npc)} kind={npc.BattleNpcKind} distance={distance:F1} targetObjectId={npc.TargetObjectId} profileName={matchesProfile}.");
            }
            else if (matchesProfile)
            {
                var distance = player == null ? -1f : Vector3.Distance(player.Position, obj.Position);
                var objectEventId = obj.Address == nint.Zero ? default : ((FFXIVGameObject*)obj.Address)->EventId;
                var objectOwnedByActiveDirector = activeDirector != null && obj.Address != nint.Zero && (objectEventId == activeDirector->Info.EventId || ((FFXIVGameObject*)obj.Address)->EventHandler == (FFXIVClientStructs.FFXIV.Client.Game.Event.EventHandler*)activeDirector);
                Service.PluginLog.Debug($"[ZodiacBuddy/LEVE] Profile object name='{obj.Name.TextValue}' kind={obj.ObjectKind} id={obj.GameObjectId} eventId=0x{objectEventId.Id:X8} entry={objectEventId.EntryId} eventContent=0x{(ushort)objectEventId.ContentId:X4} activeDirector={objectOwnedByActiveDirector} targetable={obj.IsTargetable} distance={distance:F1} position={obj.Position}.");
            }
        }

        if (GenericHelpers.TryGetAddonByName<AtkUnitBase>("SelectString", out var selectString) && selectString != null && GenericHelpers.IsAddonReady(selectString))
        {
            var master = new AddonMaster.SelectString(selectString);
            var index = 0;
            foreach (var entry in master.Entries)
                Service.PluginLog.Debug($"[ZodiacBuddy/LEVE] SelectString index={index++} text='{entry.Text}'.");
        }

        if (GenericHelpers.TryGetAddonByName<AtkUnitBase>("GuildLeve", out var addon) && addon != null && GenericHelpers.IsAddonReady(addon))
        {
            var count = addon->AtkValues[25].UInt;
            Service.PluginLog.Debug($"[ZodiacBuddy/LEVE] GuildLeve visible count={count}.");
            for (var i = 0; i < count; i++)
            {
                var value = addon->AtkValues[626 + i * 2];
                if (!IsStringValue(value.Type))
                    break;

                var name = MemoryHelper.ReadSeStringNullTerminated((nint)value.String.Value).GetText();
                var leveId = ResolveLeveId(name);
                Service.PluginLog.Debug($"[ZodiacBuddy/LEVE] Offering index={i} leveId={leveId} name='{name}' selected={leveId == selected.LeveId}.");
            }
        }

        if (GenericHelpers.TryGetAddonByName<AtkUnitBase>("JournalDetail", out var journalDetail) && journalDetail != null && GenericHelpers.IsAddonReady(journalDetail))
            Service.PluginLog.Debug($"[ZodiacBuddy/LEVE] JournalDetail canInitiate={new AddonMaster.JournalDetail(journalDetail).CanInitiate}.");

        if (GenericHelpers.TryGetAddonByName<AtkUnitBase>("SelectYesno", out var yesNo) && yesNo != null && GenericHelpers.IsAddonReady(yesNo))
        {
            var yesNoMaster = new AddonMaster.SelectYesno(yesNo);
            Service.PluginLog.Debug($"[ZodiacBuddy/LEVE] SelectYesno prompt='{yesNoMaster.Text}' buttons={yesNoMaster.ButtonsVisible}.");
        }

        var automationSnapshot = automation.GetLeveAutomationSnapshot();
        if (automationSnapshot.State != LeveAutomationState.Idle)
            Service.PluginLog.Debug($"[ZodiacBuddy/LEVE] Automation state={automationSnapshot.State} leveId={automationSnapshot.LeveId} visitedMarkers={automationSnapshot.VisitedMarkers} combatTargetId={automationSnapshot.CombatTargetId} rsrOwned={automationSnapshot.RsrOwned} status='{automationSnapshot.Status}'.");

        var hud = AgentHUD.Instance();
        if (hud != null)
        {
            foreach (var marker in hud->MapMarkers)
            {
                if (marker.IconId != LeveMarkerIconId)
                    continue;

                var tooltip = marker.TooltipString == null ? string.Empty : marker.TooltipString->ToString();
                Service.PluginLog.Debug($"[ZodiacBuddy/LEVE] Marker icon={marker.IconId} tooltip='{tooltip}' radius={marker.Radius:F1} position=({marker.Position.X:F1},{marker.Position.Y:F1},{marker.Position.Z:F1}) selectedName={tooltip.Equals(selected.Name, StringComparison.OrdinalIgnoreCase)}.");
            }
        }
    }

    private static System.Collections.Generic.HashSet<string> GetProfileObjectNames(uint leveId)
    {
        var names = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!LeveExecutionProfiles.TryGet(leveId, out var spec))
            return names;
        foreach (var name in new[] { spec.PriorityTargetName, spec.ObjectiveObjectName, spec.ProtectedChargeName, spec.ItemSourceName, spec.PrimeTargetName, spec.EmergedTargetName })
            if (!string.IsNullOrEmpty(name))
                names.Add(name);
        if (spec.Kind == LeveExecutionKind.BeckonEscort)
            names.Add(LeveExecutionProfiles.GetBeckonEscortName());
        return names;
    }

    private static bool MatchesProfileObject(IGameObject obj, uint leveId, System.Collections.Generic.HashSet<string> profileNames)
    {
        if (profileNames.Contains(obj.Name.TextValue))
            return true;

        if (!LeveExecutionProfiles.TryGet(leveId, out var spec))
            return false;

        if (obj is IBattleNpc npc)
        {
            if ((spec.PriorityTargetBNpcNameId != 0 && npc.NameId == spec.PriorityTargetBNpcNameId)
                || (spec.ProtectedChargeBNpcNameId != 0 && npc.NameId == spec.ProtectedChargeBNpcNameId)
                || (spec.ItemSourceBNpcNameId != 0 && npc.NameId == spec.ItemSourceBNpcNameId)
                || (spec.EmergedTargetBNpcNameId != 0 && npc.NameId == spec.EmergedTargetBNpcNameId)
                || (spec.Kind == LeveExecutionKind.BeckonEscort && npc.NameId == LeveExecutionProfiles.BeckonEscortBNpcNameId))
                return true;
        }

        return (spec.ObjectiveObjectBaseIds is { Length: > 0 } && spec.ObjectiveObjectBaseIds.Contains(obj.BaseId))
            || (spec.PrimeTargetBaseIds is { Length: > 0 } && spec.PrimeTargetBaseIds.Contains(obj.BaseId));
    }

    private static bool IsLeveDirectorObject(IGameObject obj)
    {
        if (obj.Address == nint.Zero)
            return false;
        var content = ((FFXIVGameObject*)obj.Address)->EventId.ContentId;
        return content is EventHandlerContent.BattleLeveDirector or EventHandlerContent.CompanyLeveDirector;
    }

    private static uint ResolveLeveId(string name)
    {
        foreach (var leve in Service.DataManager.GetExcelSheet<Leve>())
        {
            if (leve.Name.ExtractText().Equals(name, StringComparison.OrdinalIgnoreCase))
                return leve.RowId;
        }

        return 0;
    }

    private static bool IsStringValue(ValueType type)
        => type is ValueType.String or ValueType.ManagedString or ValueType.ConstString;

    private static bool MatchesFilter(LeveObjectiveDefinition target, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return true;

        var query = value.Trim();
        return target.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || target.Issuer.Contains(query, StringComparison.OrdinalIgnoreCase)
            || target.ZoneName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || target.LeveId.ToString().Contains(query, StringComparison.OrdinalIgnoreCase);
    }
}
