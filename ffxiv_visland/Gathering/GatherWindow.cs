using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Numerics;
using visland.Helpers;
using visland.IPC;
using static visland.Gathering.GatherRouteDB;

namespace visland.Gathering;

public class GatherWindow : Window, IDisposable {
    private readonly UITree _tree = new();
    private readonly List<System.Action> _postDraw = [];

    public GatherRouteDB RouteDB = null!;
    public GatherRouteExec Exec => Service.RouteExec;
    public GatherDebug _debug = null!;
    private readonly visland.Island.MaterialLedgerTab _materials = new();
    private visland.Island.AutomationTab _automation = null!;

    private int selectedRouteIndex = -1;
    private static bool loop;

    private Vector4 greenColor = new Vector4(0x5C, 0xB8, 0x5C, 0xFF) / 0xFF;
    private Vector4 redColor = new Vector4(0xD9, 0x53, 0x4F, 0xFF) / 0xFF;

    private string searchString = string.Empty;
    private readonly List<Route> _filteredRoutes = [];
    private bool _searchChanged;
    private readonly HashSet<string> _openGroups = [];
    private HashSet<string> _preSearchOpenGroups = [];
    // 清單與編輯器唯一的路線來源。搜尋字串一非空就以過濾結果為準，
    // 所以「搜尋不到任何路線」顯示的是空清單，不是整份路線表。
    private List<Route> VisibleRoutes => searchString.Length > 0 ? _filteredRoutes : RouteDB.Routes;
    private FontAwesomeIcon PlayIcon => Exec.CurrentRoute != null && !Exec.Paused ? FontAwesomeIcon.Pause : FontAwesomeIcon.Play;
    private string PlayTooltip => Exec.CurrentRoute == null ? "Start Route".Loc() : Exec.Paused ? "Resume Route".Loc() : "Pause Route".Loc();

    public GatherWindow() : base("Gathering Automation".Loc(), ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse) {
        Size = new Vector2(800, 800);
        SizeCondition = ImGuiCond.FirstUseEver;
        RouteDB = Service.Config.Get<GatherRouteDB>();

        _debug = new(Exec);
        // 這裡才建:AutomationTab 在建構時就抓四個設定節點,而 Configuration 是在 Service.Init
        // 裡初始化的 —— 用欄位初始式會在建構函式本體之前跑,順序上比較脆弱。
        _automation = new();
    }

    // 輸入框每改一個字只改記憶體；整份檔（含全部路線）等沒有任何控制項在編輯時才寫一次。
    // 用「沒有控制項在編輯」而不是逐個 IsItemDeactivatedAfterEdit：群組名稱框在右鍵選單裡，選單關掉時那一幀不會再畫到它。
    private bool _editPending;

    private void MarkEdited() => _editPending = true;

    private void FlushEdit() {
        if (!_editPending)
            return;
        _editPending = false;
        RouteDB.NotifyModified();
    }

    public override void Update() {
        base.Update();
        if (_editPending && !ImGui.IsAnyItemActive())
            FlushEdit();
    }

    public override void OnClose() {
        base.OnClose();
        FlushEdit();
    }

    public void Dispose() => FlushEdit();

    public override void Draw() {
        using var tabs = ImRaii.TabBar("Tabs");
        if (tabs) {
            using (var tab = ImRaii.TabItem("Routes".Loc()))
                if (tab) {
                    DrawExecution();
                    ImGui.Separator();
                    ImGui.Spacing();

                    var cra = ImGui.GetContentRegionAvail();
                    var sidebar = cra with { X = cra.X * 0.40f };
                    var editor = cra with { X = cra.X * 0.60f };

                    DrawSidebar(sidebar);
                    ImGui.SameLine();
                    DrawEditor(editor);

                    foreach (var a in _postDraw)
                        a();
                    _postDraw.Clear();
                }
            using (var tab = ImRaii.TabItem("Material Ledger".Loc()))
                if (tab)
                    _materials.Draw();
            using (var tab = ImRaii.TabItem("Automation".Loc()))
                if (tab)
                    _automation.Draw();
            using (var tab = ImRaii.TabItem("Debug".Loc()))
                if (tab) {
                    ImGui.TextDisabled("Plugin log is available via /xllog or Dalamud log window.".Loc());
                    _debug.Draw();
                }
        }
    }

    private void DrawExecution() {
        ImGui.Text($"{"Status:".Loc()} ");
        ImGui.SameLine();

        if (Exec.CurrentRoute != null)
            Utils.FlashText((Exec.Paused ? "PAUSED" : Exec.Waiting ? "WAITING" : "RUNNING").Loc(), new Vector4(1.0f, 1.0f, 1.0f, 1.0f), Exec.Paused ? new Vector4(1.0f, 0.0f, 0.0f, 1.0f) : new Vector4(0.0f, 1.0f, 0.0f, 1.0f), 2);
        ImGui.SameLine();

        if (Exec.CurrentRoute == null || Exec.CurrentWaypoint >= Exec.CurrentRoute.Waypoints.Count) {
            ImGui.Text("Route not running".Loc());
            return;
        }

        if (Exec.CurrentRoute != null) // Finish() call could've reset it
        {
            ImGui.SameLine();
            ImGui.Text(StepLine(Exec.CurrentRoute, Exec.CurrentWaypoint));

            if (Exec.Waiting) {
                ImGui.SameLine();
                ImGui.Text("waiting ??ms".Loc(Exec.WaitUntil - Environment.TickCount64));
            }

            if (Exec.DutyResumePending) {
                ImGui.SameLine();
                ImGui.TextColored(ImGuiColors.DalamudYellow, "(paused for duty, resumes on return)".Loc());
            }
        }

        ImGui.SameLine();
        if (_stateLine == null || _stateLineState != Exec.CurrentState) {
            _stateLineState = Exec.CurrentState;
            _stateLine = "State: ??".Loc(_stateLineState);
        }
        ImGui.Text(_stateLine);
    }

    // 狀態列與清單標籤的快取：鍵涵蓋組字串用到的每個輸入（Loc 表只在載入時建一次），
    // 所以畫出來的字與每幀重組完全相同，只是輸入沒變的幀不再配置新字串。
    private string? _stateLine;
    private GatherRouteExec.State _stateLineState;
    private string? _stepLine, _stepLineName;
    private int _stepLineIndex;
    private Vector3 _stepLinePos;

    private string StepLine(Route route, int index) {
        var pos = route.Waypoints[index].Position;
        if (_stepLine == null || _stepLineIndex != index || _stepLineName != route.Name || !SameBits(_stepLinePos, pos)) {
            _stepLineIndex = index;
            _stepLineName = route.Name;
            _stepLinePos = pos;
            _stepLine = $"{route.Name}: " + "Step #??".Loc(index + 1) + $" {pos}";
        }
        return _stepLine;
    }

    // 逐位元比：-0 與 0 格式化結果不同（"-0"／"0"），用 == 會把兩者當成同一個鍵。
    private static bool SameBits(Vector3 a, Vector3 b)
        => BitConverter.SingleToInt32Bits(a.X) == BitConverter.SingleToInt32Bits(b.X)
        && BitConverter.SingleToInt32Bits(a.Y) == BitConverter.SingleToInt32Bits(b.Y)
        && BitConverter.SingleToInt32Bits(a.Z) == BitConverter.SingleToInt32Bits(b.Z);

    private unsafe void DrawSidebar(Vector2 size) {
        using (ImRaii.Child("Sidebar", size, false)) {
            if (ImGuiComponents.IconButton(FontAwesomeIcon.Plus)) {
                RouteDB.Routes.Add(new() { Name = "Unnamed Route".Loc() });
                RouteDB.NotifyModified();
            }

            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Create a New Route".Loc());
            ImGui.SameLine();

            if (ImGuiComponents.IconButton(FontAwesomeIcon.FileImport))
                TryImport(RouteDB);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Import Route from Clipboard".Loc());

            ImGui.SameLine();
            if (ImGuiComponents.IconButton(FontAwesomeIcon.Cog))
                ImGui.OpenPopup("Advanced Options");
            DrawRouteSettingsPopup();

            ImGui.SameLine();
            RapidImport();

            ImGui.TextV("Search:".Loc() + " ");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(-1);
            var wasSearching = searchString.Length > 0;
            if (ImGui.InputText("###RouteSearch", ref searchString, 500)) {
                if (!wasSearching) // 清掉搜尋字串時還原成搜尋前的展開狀態
                    _preSearchOpenGroups = [.. _openGroups];
                _searchChanged = true;
                RefreshFilteredRoutes();
            }

            ImGui.Separator();

            using (ImRaii.Child("routes"))
                DrawRouteList();
        }
    }

    // 群組節點的標籤與右鍵選單委派、路線列的標籤，都依清單位置快取；鍵不符就照原本的寫法重組。
    // 委派讀 _routeListGroups：它只在 RawNode 內同步呼叫，當下就是這一幀的群組清單。
    private sealed class GroupRow {
        public string? Source, Label;
        public System.Action ContextMenu = null!;
    }
    private readonly List<GroupRow> _groupRows = [];
    private List<string> _routeListGroups = [];
    private readonly List<string> _routeListGroupSources = [];
    private readonly List<(string? Name, int Steps, string? Label)> _routeLabels = [];

    // GetGroups 的結果只取決於各路線的群組字串；全部與上次同一個參考、也都非空才沿用。
    // 有空字串時一定重跑，因為 GetGroups 會把空群組改寫成 "Ungrouped"，這個副作用要照舊在同一幀發生。
    private List<string> RouteListGroups() {
        var routes = RouteDB.Routes;
        var same = _routeListGroupSources.Count == routes.Count;
        for (var k = 0; same && k < routes.Count; k++) {
            var g = routes[k].Group;
            same = !string.IsNullOrEmpty(g) && ReferenceEquals(g, _routeListGroupSources[k]);
        }
        if (!same) {
            _routeListGroups = GetGroups(RouteDB, true);
            _routeListGroupSources.Clear();
            foreach (var r in routes)
                _routeListGroupSources.Add(r.Group);
        }
        return _routeListGroups;
    }

    private string GroupNodeLabel(int index, string groupLabel) {
        while (_groupRows.Count <= index) {
            var k = _groupRows.Count;
            _groupRows.Add(new() { ContextMenu = () => ContextMenuGroup(_routeListGroups[k]) });
        }
        var row = _groupRows[index];
        if (row.Label == null || row.Source != groupLabel) {
            row.Source = groupLabel;
            row.Label = $"{groupLabel}###{index}";
        }
        return row.Label;
    }

    private string RouteLabel(int index, Route route) {
        while (_routeLabels.Count <= index)
            _routeLabels.Add(default);
        var (name, steps, label) = _routeLabels[index];
        if (label == null || name != route.Name || steps != route.Waypoints.Count) {
            label = $"{route.Name} ({"?? steps".Loc(route.Waypoints.Count)})";
            _routeLabels[index] = (route.Name, route.Waypoints.Count, label);
        }
        return label;
    }

    private void DrawRouteList() {
        var searching = searchString.Length > 0;
        var matchCounts = searching ? VisibleRoutes.GroupBy(r => r.Group).ToDictionary(g => g.Key, g => g.Count()) : null;
        if (!searching)
            _openGroups.Clear();

        var groups = RouteListGroups();
        foreach (var group in groups) {
            var matches = matchCounts?.GetValueOrDefault(group) ?? 0;
            if (_searchChanged) // 有命中的群組展開；清掉搜尋時還原
                ImGui.SetNextItemOpen(searching ? matches > 0 : _preSearchOpenGroups.Contains(group), ImGuiCond.Always);
            var groupName = group == "None" ? "None".Loc() : group;
            var groupLabel = searching ? $"{groupName} ({matches})" : groupName;
            var groupColor = searching && matches == 0 ? ImGui.GetColorU32(ImGuiCol.TextDisabled) : 0xffffffff;
            var groupIndex = groups.IndexOf(group);
            foreach (var _ in _tree.Node(GroupNodeLabel(groupIndex, groupLabel), color: groupColor, contextMenu: _groupRows[groupIndex].ContextMenu)) {
                if (!searching)
                    _openGroups.Add(group);
                for (var i = 0; i < VisibleRoutes.Count; i++) {
                    var route = VisibleRoutes[i];
                    var routeGroup = string.IsNullOrEmpty(route.Group) ? "None" : route.Group;
                    if (routeGroup == group) {
                        var routeLabel = RouteLabel(i, route);
                        if (searching) { // 自己畫標籤，才能把命中的字上色
                            var textPos = ImGui.GetCursorScreenPos();
                            if (ImGui.Selectable($"###{i}", i == selectedRouteIndex, ImGuiSelectableFlags.None, new Vector2(0, ImGui.GetTextLineHeight())))
                                selectedRouteIndex = i;
                            DrawHighlightedLabel(textPos, routeLabel, route.Name.Length);
                        }
                        else if (ImGui.Selectable($"{routeLabel}###{i}", i == selectedRouteIndex))
                            selectedRouteIndex = i;
                        //if (ImRaii.ContextPopup($"{route.Name}{i}"))
                        //{
                        //    selectedRouteIndex = i;
                        //    ContextMenuRoute(routeSource[i]);
                        //}
                    }
                }
            }
        }
        _searchChanged = false;
    }

    // 只比對前 searchableLength 個字（路線名），「(n 步)」後綴不會被標色。
    private void DrawHighlightedLabel(Vector2 pos, string label, int searchableLength) {
        var drawList = ImGui.GetWindowDrawList();
        var textColor = ImGui.GetColorU32(ImGuiCol.Text);
        var matchColor = ImGui.GetColorU32(ImGuiColors.ParsedGold);
        var underlineY = pos.Y + ImGui.GetTextLineHeight();

        void Segment(string text, bool match) {
            if (text.Length == 0) return;
            var width = ImGui.CalcTextSize(text).X;
            drawList.AddText(pos, match ? matchColor : textColor, text);
            if (match)
                drawList.AddLine(new Vector2(pos.X, underlineY), new Vector2(pos.X + width, underlineY), matchColor);
            pos.X += width;
        }

        var cursor = 0;
        var searchable = label[..searchableLength];
        for (var idx = searchable.IndexOf(searchString, StringComparison.OrdinalIgnoreCase); idx >= 0; idx = searchable.IndexOf(searchString, cursor, StringComparison.OrdinalIgnoreCase)) {
            Segment(label[cursor..idx], false);
            Segment(label.Substring(idx, searchString.Length), true);
            cursor = idx + searchString.Length;
        }
        Segment(label[cursor..], false);
    }

    private void RefreshFilteredRoutes() {
        _filteredRoutes.Clear();
        if (searchString.Length == 0)
            return;

        _filteredRoutes.AddRange(RouteDB.Routes.Where(route => route.Name.Contains(searchString, StringComparison.CurrentCultureIgnoreCase) || route.Group.Contains(searchString, StringComparison.CurrentCultureIgnoreCase)));
    }

    internal static bool RapidImportEnabled = false;
    private void RapidImport() {
        if (ImGui.Checkbox("Enable Rapid Import".Loc(), ref RapidImportEnabled))
            ImGui.SetClipboardText("");

        ImGuiComponents.HelpMarker("Import multiple presets with ease by simply copying them. Visland will read your clipboard and attempt to import whatever you copy. Your clipboard will be cleared upon enabling.".Loc());
        if (RapidImportEnabled) {
            try {
                var text = ImGui.GetClipboardText();
                if (text != "") {
                    TryImport(RouteDB);
                    ImGui.SetClipboardText("");
                }
            }
            catch (Exception e) {
                Service.Log.Error(e, "Rapid import failed");
            }
        }
    }

    private void DrawRouteSettingsPopup() {
        using var popup = ImRaii.Popup("Advanced Options");
        if (popup.Success) {
            Utils.DrawSection("Global Route Editing Options".Loc(), ImGuiColors.ParsedGold);
            ImGui.SliderFloat("Default Waypoint Radius".Loc(), ref RouteDB.DefaultWaypointRadius, 0, 100);
            if (ImGui.IsItemDeactivatedAfterEdit())
                RouteDB.NotifyModified();
            ImGui.SliderFloat("Default Interaction Radius".Loc(), ref RouteDB.DefaultInteractionRadius, 0, 100);
            if (ImGui.IsItemDeactivatedAfterEdit())
                RouteDB.NotifyModified();

            Utils.DrawSection("Global Route Operation Options".Loc(), ImGuiColors.ParsedGold);

            if (ImGui.Checkbox("Auto Enable Island Sanctuary Gather Mode".Loc(), ref RouteDB.GatherModeOnStart))
                RouteDB.NotifyModified();
            ImGuiComponents.HelpMarker("Enables \"Gather Mode\" when on your Island Sanctuary automatically when commencing a route.".Loc());

            if (ImGui.Checkbox("Stop Route on Error".Loc(), ref RouteDB.DisableOnErrors))
                RouteDB.NotifyModified();
            ImGuiComponents.HelpMarker("Stops executing a route when you encounter a node you can't gather from due to full inventory.".Loc());

            if (ImGui.Checkbox("Teleport between zones".Loc(), ref RouteDB.TeleportBetweenZones))
                RouteDB.NotifyModified();

            if (ImGui.Checkbox("Pathfind every waypoint with vnavmesh".Loc(), ref RouteDB.PathfindAllWaypoints))
                RouteDB.NotifyModified();
            ImGuiComponents.HelpMarker("Moves between waypoints along a vnavmesh path even when the waypoint's own \"Pathfind?\" box is unticked, so the character walks around obstacles instead of running straight into them. The path still ends at the original waypoint. Falls back to running straight for that leg when vnavmesh isn't loaded, its navmesh isn't built yet, or no path is found.".Loc());

            ImGui.SliderFloat("Don't mount for legs shorter than (yalms)".Loc(), ref RouteDB.NoMountUnderDistance, 0, 100);
            if (ImGui.IsItemDeactivatedAfterEdit())
                RouteDB.NotifyModified();
            ImGuiComponents.HelpMarker("When a leg that would mount is shorter than this, walk it instead. Uses the length of the vnavmesh path, or the straight-line distance when moving straight (flying legs only skip the mount when a walkable path reaches the waypoint). Never dismounts you if you're already mounted. 0 turns this off.".Loc());

            var tataruOpen = ImGui.TreeNodeEx("Tataru notifications###VislandRouteTataru".Loc());
            if (tataruOpen) {
                try {
                    if (ImGui.Checkbox("Have Tataru speak when a route finishes".Loc(), ref RouteDB.TataruPraiseOnRouteDone))
                        RouteDB.NotifyModified();
                    ImGuiComponents.HelpMarker("Requires the TataruPraise plugin. Only fires when the route reaches its last waypoint without looping; stopping it yourself stays silent.".Loc());

                    if (ImGui.Checkbox("Have Tataru speak when a route is stopped by errors".Loc(), ref RouteDB.TataruPraiseOnErrorStop))
                        RouteDB.NotifyModified();
                    ImGuiComponents.HelpMarker("Requires the TataruPraise plugin, and only happens while \"Stop Route on Error\" is on. Uses its \"need help\" line rather than the \"route finished\" one.".Loc());
                }
                finally {
                    ImGui.TreePop();
                }
            }

            var dutyPauseOpen = ImGui.TreeNodeEx("Duty Finder pause and resume###VislandRouteDutyPause".Loc());
            if (dutyPauseOpen) {
                try {
                    if (ImGui.Checkbox("Pause route when a duty pops".Loc(), ref RouteDB.PauseRouteForDuty))
                        RouteDB.NotifyModified();
                    ImGuiComponents.HelpMarker("Pauses a running gathering route when the duty ready window appears or you enter a duty, and remembers the step. The duty ready window is never clicked. Routes started inside a duty are not paused. Does not apply to the island tour.".Loc());

                    if (ImGui.Checkbox("Resume route after returning from the duty".Loc(), ref RouteDB.ResumeRouteAfterDuty))
                        RouteDB.NotifyModified();
                    ImGuiComponents.HelpMarker("Resumes a route paused for a duty from the step it stopped at, once you are back on the same map, out of the duty, done loading and free to act for ??s. Also resumes if the duty ready window is cancelled. Does not resume if you stop the route, start another route or unpause it yourself, if you stay on a different map for ??s, or after ?? minutes.".Loc(Helpers.RouteDutyPause.ResumeSettleMs / 1000, Helpers.RouteDutyPause.OtherMapGraceMs / 1000, Helpers.RouteDutyPause.MaxPauseMs / 60_000));
                }
                finally {
                    ImGui.TreePop();
                }
            }

            Utils.WorkInProgressIcon();
            ImGui.SameLine();
            if (ImGui.Checkbox("Auto Gather".Loc(), ref RouteDB.AutoGather))
                RouteDB.NotifyModified();
            ImGuiComponents.HelpMarker("Applies to non-island routes only. Will auto gather the item in the \"Item Target\" field and use the best actions available.".Loc());

            Utils.DrawSection("Global Route Extras".Loc(), ImGuiColors.ParsedGold);

            var extrasOpen = ImGui.TreeNodeEx("Materia, repair, purify, AutoRetainer, food###VislandRouteExtras".Loc());
            if (extrasOpen) {
                try {
                    if (ImGui.Checkbox("Extract materia during routes".Loc(), ref RouteDB.ExtractMateria))
                        RouteDB.NotifyModified();
                    if (ImGui.Checkbox("Repair gear during routes".Loc(), ref RouteDB.RepairGear))
                        RouteDB.NotifyModified();
                    ImGui.SliderFloat("Repair percentage threshold".Loc(), ref RouteDB.RepairPercent, 0, 100);
                    if (ImGui.IsItemDeactivatedAfterEdit())
                        RouteDB.NotifyModified();
                    if (ImGui.Checkbox("Purify collectables during routes".Loc(), ref RouteDB.PurifyCollectables))
                        RouteDB.NotifyModified();
                    ImGuiComponents.HelpMarker("Also known as ??".Loc(Addon.GetRow(2160)!.Value.Text));
                    if (ImGui.Checkbox("Check AutoRetainer during routes".Loc(), ref RouteDB.AutoRetainerIntegration))
                        RouteDB.NotifyModified();
                    ImGuiComponents.HelpMarker("Will enable multi mode when you have any retainers or submarines returned across any enabled characters. Requires the current character to be set as the Preferred Character and the Teleport to FC config enabled in AutoRetainer.".Loc());
                    if (UICombo.ExcelSheetCombo("##Foods", out Item i, _ => $"[{RouteDB.GlobalFood}] {Item.GetRow((uint)RouteDB.GlobalFood)?.Name}", x => $"[{x.RowId}] {x.Name}", x => x.ItemUICategory.RowId == 46)) {
                        RouteDB.GlobalFood = (int)i.RowId;
                        RouteDB.NotifyModified();
                    }
                    if (RouteDB.GlobalFood != 0) {
                        ImGui.SameLine();
                        if (ImGui.IconButton(FontAwesomeIcon.Undo, "ClearGlobalFood")) {
                            RouteDB.GlobalFood = 0;
                            RouteDB.NotifyModified();
                        }
                    }
                    ImGuiComponents.HelpMarker("Food set here will apply to all routes unless overwritten in the route itself.".Loc());
                }
                finally {
                    ImGui.TreePop();
                }
            }
        }
    }

    private void DrawEditor(Vector2 size) {
        if (selectedRouteIndex == -1) return;

        var routeSource = VisibleRoutes;
        if (routeSource.Count == 0) return;
        var route = selectedRouteIndex >= routeSource.Count ? routeSource.Last() : routeSource[selectedRouteIndex];

        using (ImRaii.Child("Editor", size)) {
            if (ImGuiComponents.IconButton(PlayIcon)) {
                if (Exec.CurrentRoute != null)
                    Exec.Paused = !Exec.Paused;
                if (Exec.CurrentRoute == null && route.Waypoints.Count > 0)
                    Exec.Start(route, 0, true, loop, route.Waypoints[0].Pathfind);
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(PlayTooltip);
            ImGui.SameLine();

            ImGui.PushStyleColor(ImGuiCol.Button, loop ? greenColor : redColor);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, loop ? greenColor : redColor);
            if (ImGuiComponents.IconButton(FontAwesomeIcon.SyncAlt))
                loop ^= true;
            ImGui.PopStyleColor(2);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Loop Route".Loc());
            ImGui.SameLine();

            if (Exec.CurrentRoute != null) {
                if (ImGuiComponents.IconButton(FontAwesomeIcon.Stop))
                    Exec.Finish();
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Stop Route".Loc());
                ImGui.SameLine();
            }

            var canDelete = !ImGui.GetIO().KeyCtrl;
            using (ImRaii.Disabled(canDelete)) {
                if (ImGuiComponents.IconButton(FontAwesomeIcon.Trash)) {
                    if (Exec.CurrentRoute == route)
                        Exec.Finish();
                    RouteDB.Routes.Remove(route);
                    // 過濾清單握的是同一批參考，不一起刷新就會留下已刪路線、選取索引也跟著錯位。
                    RefreshFilteredRoutes();
                    selectedRouteIndex = Math.Min(selectedRouteIndex, VisibleRoutes.Count - 1);
                    RouteDB.NotifyModified();
                }
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("Delete Route (Hold CTRL)".Loc());
            ImGui.SameLine();

            if (ImGuiComponents.IconButton(FontAwesomeIcon.FileExport)) {
                ImGui.SetClipboardText(JsonConvert.SerializeObject(route));
            }
            if (ImGui.IsItemHovered()) {
                ImGui.SetTooltip("Export Route".Loc() + " (\uE052 Base64)");
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Right))
                    ImGui.SetClipboardText(Utils.ToCompressedBase64(route));
            }

            ImGui.SameLine();
            if (ImGuiComponents.IconButton(FontAwesomeIcon.EllipsisH))
                ImGui.OpenPopup("##MassEditing");
            DrawMassEditContextMenu(route);

            var name = route.Name;
            var group = route.Group;
            var movementType = Service.Condition[ConditionFlag.InFlight] ? Movement.MountFly : Service.Condition[ConditionFlag.Mounted] ? Movement.MountNoFly : Movement.Normal;
            ImGui.TextV("Name:".Loc() + " ");
            ImGui.SameLine();
            if (ImGui.InputText("##name", ref name, 256)) {
                route.Name = name;
                MarkEdited();
            }
            ImGui.SameLine();
            if (ImGuiComponents.IconButton(FontAwesomeIcon.Plus)) {
                Exec.Finish();
                var player = Service.ObjectTable.LocalPlayer;
                if (player != null) {
                    route.Waypoints.Add(new() { Position = player.Position, Radius = RouteDB.DefaultWaypointRadius, ZoneID = Service.ClientState.TerritoryType, Movement = movementType });
                    RouteDB.NotifyModified();
                }
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Add Waypoint: Current Position".Loc());
            ImGui.SameLine();
            if (ImGuiComponents.IconButton(FontAwesomeIcon.UserPlus)) {
                var target = Service.TargetManager.Target;
                if (target != null) {
                    route.Waypoints.Add(new() { Position = target.Position, Radius = RouteDB.DefaultInteractionRadius, ZoneID = Service.ClientState.TerritoryType, Movement = movementType, InteractWithOID = target.BaseId, InteractWithName = target.Name.ToString().ToLower() });
                    RouteDB.NotifyModified();
                    Exec.Start(route, route.Waypoints.Count - 1, false, false);
                }
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Add Waypoint: Interact with Target".Loc());

            ImGui.TextV("Group:".Loc() + " ");
            ImGui.SameLine();
            if (ImGui.InputText("##group", ref group, 256)) {
                route.Group = group;
                MarkEdited();
            }

            if (RouteDB.AutoGather) {
                ImGui.TextV("Item Target:".Loc() + " ");
                ImGui.SameLine();
                if (UICombo.ExcelSheetCombo("##Gatherables", out GatheringItem gatherable, _ => $"[{route.TargetGatherItem}] {Item.GetRow((uint)route.TargetGatherItem)?.Name.ToString()}", x => $"[{x.RowId}] {Item.GetRow(x.Item.RowId)?.Name.ToString()}", x => x.Item.RowId != 0)) {
                    route.TargetGatherItem = (int)gatherable.Item.RowId;
                    RouteDB.NotifyModified();
                }
                if (route.TargetGatherItem != 0) {
                    ImGui.SameLine();
                    if (ImGui.IconButton(FontAwesomeIcon.Undo, "ClearItemTarget")) {
                        route.TargetGatherItem = 0;
                        RouteDB.NotifyModified();
                    }
                }
            }

            using (ImRaii.Child("waypoints"))
                DrawWaypointList(route);
        }
    }

    // 航點標籤與右鍵選單委派依航點索引快取；標籤用到的欄位有任何不同就照原本的寫法重組。
    // 委派讀 _waypointListRoute：它只在 RawNode 內同步呼叫，當下就是正在畫的這條路線。
    private sealed class WaypointRow {
        public Vector3 Position;
        public Movement Movement;
        public uint Oid;
        public string? Name, Label;
        public System.Action ContextMenu = null!;
    }
    private readonly List<WaypointRow> _waypointRows = [];
    private Route? _waypointListRoute;

    private WaypointRow WaypointRowFor(int i, Waypoint wp) {
        while (_waypointRows.Count <= i) {
            var k = _waypointRows.Count;
            _waypointRows.Add(new() { ContextMenu = () => ContextMenuWaypoint(_waypointListRoute!, k) });
        }
        var row = _waypointRows[i];
        if (row.Label == null || !SameBits(row.Position, wp.Position) || row.Movement != wp.Movement || row.Oid != wp.InteractWithOID || row.Name != wp.InteractWithName) {
            row.Position = wp.Position;
            row.Movement = wp.Movement;
            row.Oid = wp.InteractWithOID;
            row.Name = wp.InteractWithName;
            row.Label = $"#{i + 1}: [x: {wp.Position.X:f0}, y: {wp.Position.Y:f0}, z: {wp.Position.Z:f0}] ({wp.Movement}) {(wp.InteractWithOID != 0 ? $" @ {wp.InteractWithName} ({wp.InteractWithOID:X})" : "")}###{i}";
        }
        return row;
    }

    private void DrawWaypointList(Route route) {
        _waypointListRoute = route;
        for (var i = 0; i < route.Waypoints.Count; ++i) {
            var wp = route.Waypoints[i];
            var row = WaypointRowFor(i, wp);
            foreach (var wn in _tree.Node(row.Label!, color: wp.IsPhantom ? ImGuiColors.HealerGreen.ToHex() : 0xffffffff, contextMenu: row.ContextMenu))
                DrawWaypoint(wp);
        }
    }

    private bool pathfind;
    private uint zoneID;
    private float radius;
    private InteractionType interaction;
    private void DrawMassEditContextMenu(Route route) {
        using var popup = ImRaii.Popup("##MassEditing");
        if (!popup) return;

        Utils.DrawSection("Route Settings".Loc(), ImGuiColors.ParsedGold);
        if (UICombo.ExcelSheetCombo("##Foods", out Item i, _ => $"[{route.Food}] {Item.GetRow((uint)route.Food)?.Name}", x => $"[{x.RowId}] {x.Name}", x => x.ItemUICategory.RowId == 46)) {
            route.Food = (int)i.RowId;
            RouteDB.NotifyModified();
        }
        if (RouteDB.GlobalFood != 0) {
            ImGui.SameLine();
            if (ImGui.IconButton(FontAwesomeIcon.Undo, "ClearLocalFood")) {
                route.Food = 0;
                RouteDB.NotifyModified();
            }
        }
        ImGuiComponents.HelpMarker("Food set here will apply to this route only and overrides the global food setting.".Loc());

        Utils.DrawSection("Mass Editing".Loc(), ImGuiColors.ParsedGold);
        ImGui.Checkbox("Pathfind".Loc(), ref pathfind);
        ImGui.SameLine();
        if (ImGui.Button("Apply All".Loc() + "###Pathfind")) {
            route?.Waypoints.ForEach(x => x.Pathfind = pathfind);
            RouteDB.NotifyModified();
        }

        ImGui.InputUInt("Zone".Loc(), ref zoneID);
        ImGui.SameLine();
        if (ImGui.Button("Apply All".Loc() + "###Zone")) {
            route?.Waypoints.ForEach(x => x.ZoneID = zoneID);
            RouteDB.NotifyModified();
        }

        ImGui.InputFloat("Radius".Loc(), ref radius);
        ImGui.SameLine();
        if (ImGui.Button("Apply All".Loc() + "###Radius")) {
            route?.Waypoints.ForEach(x => x.Radius = radius);
            RouteDB.NotifyModified();
        }

        UICombo.Enum("Interaction type".Loc(), ref interaction);
        ImGui.SameLine();
        if (ImGui.Button("Apply All".Loc() + "###Interaction")) {
            route?.Waypoints.ForEach(x => x.Interaction = interaction);
            RouteDB.NotifyModified();
        }
    }

    private void DrawWaypoint(Waypoint wp) {
        if (ImGui.IconButton(FontAwesomeIcon.MapMarker) && Player.Available) {
            wp.Position = Player.Position;
            wp.ZoneID = Service.ClientState.TerritoryType;
            RouteDB.NotifyModified();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Set Position to Current".Loc());
        ImGui.SameLine();
        if (ImGui.InputFloat3("Position".Loc(), ref wp.Position))
            MarkEdited();

        if (ImGui.InputUInt("Zone ID".Loc(), ref wp.ZoneID))
            MarkEdited();

        if (ImGui.InputFloat("Radius (yalms)".Loc(), ref wp.Radius))
            MarkEdited();

        if (UICombo.Enum("Movement mode".Loc(), ref wp.Movement))
            RouteDB.NotifyModified();

        ImGui.SameLine();
        using (var noNav = ImRaii.Disabled(!Service.Navmesh.IsEnabled)) {
            if (ImGui.Checkbox("Pathfind?".Loc(), ref wp.Pathfind))
                RouteDB.NotifyModified();
        }
        if (!Service.Navmesh.IsEnabled) {
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("This features requires ?? to be installed.".Loc(NavmeshIPC.Name));
        }
        else if (RouteDB.PathfindAllWaypoints && !wp.Pathfind && ImGui.IsItemHovered()) {
            ImGui.SetTooltip("\"Pathfind every waypoint with vnavmesh\" is on in the route settings, so this waypoint is pathfound anyway.".Loc());
        }

        if (ImGuiComponents.IconButton(FontAwesomeIcon.UserPlus)) {
            if (wp.InteractWithOID == default) {
                var target = Service.TargetManager.Target;
                if (target != null) {
                    wp.Position = target.Position;
                    wp.Radius = RouteDB.DefaultInteractionRadius;
                    wp.InteractWithName = target.Name.ToString().ToLower();
                    wp.InteractWithOID = target.BaseId;
                    RouteDB.NotifyModified();
                }
            }
            else
                wp.InteractWithOID = default;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Add/Remove target from waypoint".Loc());
        ImGui.SameLine();
        if (ImGui.IconButton(FontAwesomeIcon.CommentDots)) {
            wp.showInteractions ^= true;
            RouteDB.NotifyModified();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Toggle Interactions".Loc());
        ImGui.SameLine();
        if (ImGui.IconButton(FontAwesomeIcon.Clock)) {
            wp.showWaits ^= true;
            RouteDB.NotifyModified();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Toggle Waits".Loc());

        if (wp.showInteractions) {
            if (UICombo.Enum("Interaction Type".Loc(), ref wp.Interaction))
                RouteDB.NotifyModified();
            switch (wp.Interaction) {
                case InteractionType.None: break;
                case InteractionType.Standard: break;
                case InteractionType.StartRoute:
                    if (UICombo.String("Route Name".Loc(), [.. RouteDB.Routes.Select(r => r.Name)], ref wp.RouteName))
                        RouteDB.NotifyModified();
                    break;
                case InteractionType.NodeScan:
                    ImGui.SameLine();
                    Utils.WorkInProgressIcon();
                    ImGuiComponents.HelpMarker("Node scanning will check the object table for nearby targetable gathering points, failing that will use your gatherer's reveal node ability and navigate to that. It will create a new phantom waypoint with the aforementioned information and navigate to it. Every phantom waypoint will also node scan. These special waypoints do not get saved to the route.".Loc());
                    ImGui.TextUnformatted("This feature will have trouble with land nodes at the moment.".Loc());
                    break;
            }
        }

        if (wp.showWaits) {
            if (ImGui.InputFloat2("Eorzean Time Wait".Loc(), ref wp.WaitTimeET))
                MarkEdited();
            ImGui.SliderInt("Wait (ms)".Loc(), ref wp.WaitTimeMs, 0, 60000);
            if (ImGui.IsItemDeactivatedAfterEdit())
                RouteDB.NotifyModified();
            if (UICombo.Enum("Wait for Condition".Loc(), ref wp.WaitForCondition))
                RouteDB.NotifyModified();
        }
    }

    private void ContextMenuGroup(string group) {
        var old = group;
        ImGui.TextV("Name:".Loc() + " ");
        ImGui.SameLine();
        if (ImGui.InputText("##groupname", ref group, 256)) {
            RouteDB.Routes.Where(r => r.Group == old).ToList().ForEach(r => r.Group = group);
            MarkEdited();
        }
    }

    private void ContextMenuWaypoint(Route r, int i) {
        if (ImGui.MenuItem("Execute this step only".Loc()))
            Exec.Start(r, i, false, false, r.Waypoints[i].Pathfind);

        if (ImGui.MenuItem("Execute route once starting from this step".Loc()))
            Exec.Start(r, i, true, false, r.Waypoints[i].Pathfind);

        if (ImGui.MenuItem("Execute route starting from this step and then loop".Loc()))
            Exec.Start(r, i, true, true, r.Waypoints[i].Pathfind);

        var movementType = Service.Condition[ConditionFlag.InFlight] ? Movement.MountFly : Service.Condition[ConditionFlag.Mounted] ? Movement.MountNoFly : Movement.Normal;
        var target = Service.TargetManager.Target;

        if (ImGui.MenuItem("Swap to ??".Loc((r.Waypoints[i].InteractWithOID != default ? "normal waypoint" : "interact waypoint").Loc()))) {
            _postDraw.Add(() => {
                r.Waypoints[i].InteractWithOID = r.Waypoints[i].InteractWithOID != default ? default : target?.BaseId ?? default;
                RouteDB.NotifyModified();
            });
        }

        if (ImGui.MenuItem("Insert step above".Loc())) {
            _postDraw.Add(() => {
                if (i >= 0 && i < r.Waypoints.Count) {
                    if (Exec.CurrentRoute == r)
                        Exec.Finish();
                    if (Service.ObjectTable.LocalPlayer != null) {
                        r.Waypoints.Insert(i, new() { Position = Player.Position, Radius = RouteDB.DefaultWaypointRadius, ZoneID = Service.ClientState.TerritoryType, Movement = movementType });
                        RouteDB.NotifyModified();
                    }
                }
            });
        }
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) {
            _postDraw.Add(() => {
                if (i >= 0 && i < r.Waypoints.Count) {
                    if (Exec.CurrentRoute == r)
                        Exec.Finish();
                    if (target != null) {
                        r.Waypoints.Insert(i, new() { Position = target.Position, Radius = RouteDB.DefaultInteractionRadius, ZoneID = Service.ClientState.TerritoryType, Movement = movementType, InteractWithOID = target.BaseId, InteractWithName = target.Name.ToString().ToLower() });
                        RouteDB.NotifyModified();
                    }
                }
            });
        }

        if (ImGui.MenuItem("Insert step below".Loc())) {
            _postDraw.Add(() => {
                if (i >= 0 && i < r.Waypoints.Count) {
                    if (Exec.CurrentRoute == r)
                        Exec.Finish();
                    if (Service.ObjectTable.LocalPlayer != null) {
                        r.Waypoints.Insert(i + 1, new() { Position = Player.Position, Radius = RouteDB.DefaultWaypointRadius, ZoneID = Service.ClientState.TerritoryType, Movement = movementType });
                        RouteDB.NotifyModified();
                    }
                }
            });
        }
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) {
            _postDraw.Add(() => {
                if (i >= 0 && i < r.Waypoints.Count) {
                    if (Exec.CurrentRoute == r)
                        Exec.Finish();
                    if (target != null) {
                        r.Waypoints.Insert(i + 1, new() { Position = target.Position, Radius = RouteDB.DefaultInteractionRadius, ZoneID = Service.ClientState.TerritoryType, Movement = movementType, InteractWithOID = target.BaseId, InteractWithName = target.Name.ToString().ToLower() });
                        RouteDB.NotifyModified();
                    }
                }
            });
        }

        if (ImGui.MenuItem("Move up".Loc())) {
            _postDraw.Add(() => {
                if (i > 0 && i < r.Waypoints.Count) {
                    if (Exec.CurrentRoute == r)
                        Exec.Finish();
                    var wp = r.Waypoints[i];
                    r.Waypoints.RemoveAt(i);
                    r.Waypoints.Insert(i - 1, wp);
                    RouteDB.NotifyModified();
                }
            });
        }

        if (ImGui.MenuItem("Move down".Loc())) {
            _postDraw.Add(() => {
                if (i + 1 < r.Waypoints.Count) {
                    if (Exec.CurrentRoute == r)
                        Exec.Finish();
                    var wp = r.Waypoints[i];
                    r.Waypoints.RemoveAt(i);
                    r.Waypoints.Insert(i + 1, wp);
                    RouteDB.NotifyModified();
                }
            });
        }

        if (ImGui.MenuItem("Delete".Loc())) {
            _postDraw.Add(() => {
                if (i < r.Waypoints.Count) {
                    if (Exec.CurrentRoute == r)
                        Exec.Finish();
                    r.Waypoints.RemoveAt(i);
                    RouteDB.NotifyModified();
                }
            });
        }
    }
}
