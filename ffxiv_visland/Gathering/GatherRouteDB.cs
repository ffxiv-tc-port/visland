using Dalamud.Game.ClientState.Conditions;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using visland.Helpers;

namespace visland.Gathering;

public class GatherRouteDB : Configuration.Node {
    // ClassJob row IDs used for gathering job swaps.
    public const uint ClassJobMiner = 16;
    public const uint ClassJobBotanist = 17;
    public const uint ClassJobFisher = 18;

    public enum Movement {
        Normal = 0,
        MountFly = 1,
        MountNoFly = 2,
    }

    public enum InteractionType {
        None = 0,
        Standard = 1,
        StartRoute = 9,
        NodeScan = 12,
    }

    public class Waypoint {
        public Vector3 Position;
        public uint ZoneID;
        public float Radius;
        public Movement Movement;
        public bool Pathfind = true;
        public uint InteractWithOID;
        public string InteractWithName = "";
        public Vector3 InteractWithPosition;

        public bool showInteractions;
        public InteractionType Interaction = InteractionType.Standard;
        public string RouteName = "";

        public bool showWaits;
        public ConditionFlag WaitForCondition;
        public int WaitTimeMs;
        public Vector2 WaitTimeET;

        public bool NeedsMount => Movement is Movement.MountFly or Movement.MountNoFly;
        public uint GatheringType => IsNode ? GatheringPoint.GetRow(InteractWithOID)!.Value.GatheringPointBase.Value.GatheringType.RowId : 99;
        public bool IsNode => GatheringPoint.Get().HasRow(InteractWithOID);
        public uint NodeJob => GatheringType switch {
            _ when !IsNode => 0,
            0 or 1 => ClassJobMiner,
            2 or 3 => ClassJobBotanist,
            4 or 5 => ClassJobFisher,
            _ => 0
        };
        public bool IsPhantom;
    }

    public class Route {
        public string Name = "";
        public string Group = "";
        public int Food;
        public int TargetGatherItem;
        public List<Waypoint> Waypoints = [];
    }

    public List<Route> Routes = [];
    public float DefaultWaypointRadius = 3;
    public float DefaultInteractionRadius = 2;
    public bool GatherModeOnStart = true;
    public bool DisableOnErrors;

    public bool ExtractMateria = true;
    public bool RepairGear = true;
    public float RepairPercent = 20;
    public bool PurifyCollectables;

    public int GlobalFood;

    public bool AutoRetainerIntegration;
    public bool TeleportBetweenZones = true;
    public bool AutoGather;

    /// <summary>不管航點自己有沒有勾「尋路?」，每一段都用 vnavmesh 尋路；沒載入 vnavmesh、網格還沒建好、尋路失敗時那一段退回直線。</summary>
    public bool PathfindAllWaypoints = true;

    /// <summary>這一段（尋路路徑總長；直線移動時是直線距離）短於這個米數就不上坐騎直接走；0＝關閉。已經在坐騎上不會因此下來。</summary>
    public float NoMountUnderDistance = 20;

    /// <summary>
    /// 路線<b>整條跑完</b>時，請「塔塔露誇獎」(TataruPraise) 念一句。
    /// </summary>
    /// <remarks>
    /// 📌 預設開著，與艦隊裡其他接了 TataruPraise 的外掛一致。
    /// 🔴 <b>開著也不會憑空多出聲音</b>：沒安裝 TataruPraise 時整條路徑是安靜的 no-op；
    /// 裝了的人也要等「路線跑完」這個情境真的合成過語音才會響（那是 TataruPraise 那側的閘門）。
    /// </remarks>
    public bool TataruPraiseOnRouteDone = true;

    /// <summary>
    /// 路線因為<b>連續錯誤被自動停掉</b>時（＝<see cref="DisableOnErrors"/> 生效那一刻），
    /// 請「塔塔露誇獎」念一句（走「需要幫忙」情境，不是「路線跑完」）。
    /// </summary>
    /// <remarks>
    /// 📌 <see cref="DisableOnErrors"/> 關著的話這件事根本不會發生，這個開關也就不會被走到。
    /// </remarks>
    public bool TataruPraiseOnErrorStop = true;

    /// <summary>採集路線跑到一半副本排到（確認框出現）或進了副本，就暫停並記下航點。確認框只看不按。</summary>
    public bool PauseRouteForDuty = true;

    /// <summary>因副本暫停的路線，出本回到同一張地圖、可操作後從暫停的航點接續；上限見 <see cref="Helpers.RouteDutyPause.MaxPauseMs"/>。</summary>
    public bool ResumeRouteAfterDuty = true;

    private readonly List<string> _truncatedRoutes = [];

    internal override string? TakeLoadProblem() {
        if (_truncatedRoutes.Count == 0)
            return null;
        var msg = $"{_truncatedRoutes.Count} 條路線的航點讀到一半失敗、只保留壞點之前的航點：{string.Join("、", _truncatedRoutes)}";
        _truncatedRoutes.Clear();
        return msg;
    }

    public override void Deserialize(JObject j, JsonSerializer ser) {
        Routes.Clear();
        _truncatedRoutes.Clear();
        if (j["Routes"] is JArray ja) {
            foreach (var jr in ja) {
                var jn = jr["Name"]?.Value<string>();
                if (jn == null || jr["Waypoints"] is not JArray jw)
                    continue;

                Routes.Add(new Route {
                    Name = jn,
                    Group = jr["Group"]?.Value<string>() ?? "",
                    Food = jr["Food"]?.Value<int>() ?? 0,
                    TargetGatherItem = jr["TargetGatherItem"]?.Value<int>() ?? 0,
                    Waypoints = LoadFromJSONWaypoints(jw, out var truncated),
                });
                if (truncated)
                    _truncatedRoutes.Add(jn);
            }
        }
        DisableOnErrors = (bool?)j["DisableOnErrors"] ?? false;
        GatherModeOnStart = (bool?)j["GatherModeOnStart"] ?? true;
        DefaultWaypointRadius = (float?)j["DefaultWaypointRadius"] ?? 3;
        DefaultInteractionRadius = (float?)j["DefaultInteractionRadius"] ?? 2;
        TeleportBetweenZones = (bool?)j["TeleportBetweenZones"] ?? true;
        AutoRetainerIntegration = (bool?)j["AutoRetainerIntegration"] ?? false;
        AutoGather = (bool?)j["AutoGather"] ?? false;
        ExtractMateria = (bool?)j["ExtractMateria"] ?? true;
        RepairGear = (bool?)j["RepairGear"] ?? true;
        RepairPercent = (float?)j["RepairPercent"] ?? 20;
        PurifyCollectables = (bool?)j["Desynth"] ?? false;
        GlobalFood = (int?)j["GlobalFood"] ?? 0;
        // 🔴 缺鍵的預設值＝true，與欄位初始值一致。既有使用者的設定檔沒有這兩個鍵，
        //    寫成 ?? false 的話「新裝的人有聲音、既有使用者永遠沒有」而且完全沒有徵兆。
        TataruPraiseOnRouteDone = (bool?)j["TataruPraiseOnRouteDone"] ?? true;
        TataruPraiseOnErrorStop = (bool?)j["TataruPraiseOnErrorStop"] ?? true;
        // 缺鍵＝欄位初始值，既有使用者與新裝的人拿到同一個預設。
        PathfindAllWaypoints = (bool?)j["PathfindAllWaypoints"] ?? true;
        NoMountUnderDistance = (float?)j["NoMountUnderDistance"] ?? 20;
        PauseRouteForDuty = (bool?)j["PauseRouteForDuty"] ?? true;
        ResumeRouteAfterDuty = (bool?)j["ResumeRouteAfterDuty"] ?? true;
        // Intentionally ignore obsolete keys: Manual, GlobalManual, WasFlyingInManual,
        // LandDistance, PathFindCancellationTime, EmoteID, ActionID, ItemID, MobID, QuestID, ChatCommand, etc.
    }

    public override JObject Serialize(JsonSerializer ser) {
        JArray res = [];
        foreach (var r in Routes) {
            res.Add(new JObject {
                { "Name", r.Name },
                { "Group", r.Group },
                { "Food", r.Food },
                { "TargetGatherItem", r.TargetGatherItem },
                { "Waypoints", SaveToJSONWaypoints(r.Waypoints) },
            });
        }
        return new JObject {
            { "Routes", res },
            { "DisableOnErrors", DisableOnErrors },
            { "GatherModeOnStart", GatherModeOnStart },
            { "DefaultWaypointRadius", DefaultWaypointRadius },
            { "DefaultInteractionRadius", DefaultInteractionRadius },
            { "TeleportBetweenZones", TeleportBetweenZones },
            { "ExtractMateria", ExtractMateria },
            { "RepairGear", RepairGear },
            { "RepairPercent", RepairPercent },
            { "Desynth", PurifyCollectables },
            { "GlobalFood", GlobalFood },
            { "AutoRetainerIntegration", AutoRetainerIntegration },
            { "AutoGather", AutoGather },
            { "TataruPraiseOnRouteDone", TataruPraiseOnRouteDone },
            { "TataruPraiseOnErrorStop", TataruPraiseOnErrorStop },
            { "PathfindAllWaypoints", PathfindAllWaypoints },
            { "NoMountUnderDistance", NoMountUnderDistance },
            { "PauseRouteForDuty", PauseRouteForDuty },
            { "ResumeRouteAfterDuty", ResumeRouteAfterDuty },
        };
    }

    public static JArray SaveToJSONWaypoints(List<Waypoint> waypoints) {
        JArray jw = [];
        foreach (var wp in waypoints) {
            if (wp.IsPhantom) continue;
            jw.Add(new JObject {
                { "X", wp.Position.X },
                { "Y", wp.Position.Y },
                { "Z", wp.Position.Z },
                { "ZoneID", wp.ZoneID },
                { "Radius", wp.Radius },
                { "InteractWithName", wp.InteractWithName },
                { "Movement", wp.Movement.ToString() },
                { "InteractWithOID", wp.InteractWithOID },
                { "iX", wp.InteractWithPosition.X },
                { "iY", wp.InteractWithPosition.Y },
                { "iZ", wp.InteractWithPosition.Z },
                { "showInteractions", wp.showInteractions },
                { "Interaction", wp.Interaction.ToString() },
                { "showWaits", wp.showWaits },
                { "WaitTimeMs", wp.WaitTimeMs },
                { "WaitTimeET", new JObject {
                    { "X", wp.WaitTimeET.X },
                    { "Y", wp.WaitTimeET.Y },
                }},
                { "WaitForCondition", wp.WaitForCondition.ToString() },
                { "Pathfind", wp.Pathfind },
                { "RouteName", wp.RouteName },
            });
        }
        return jw;
    }

    public static List<Waypoint> LoadFromJSONWaypoints(JArray j) => LoadFromJSONWaypoints(j, out _);

    public static List<Waypoint> LoadFromJSONWaypoints(JArray j, out bool truncated) {
        List<Waypoint> res = [];
        truncated = false;
        try {
            foreach (var jwe in j) {
                if (jwe is not JObject o)
                    continue;

                // Parse known InteractionType values; map obsolete experimental values to None/Standard safely.
                var interactionRaw = o["Interaction"]?.Value<string>();
                var interaction = InteractionType.Standard;
                if (!string.IsNullOrEmpty(interactionRaw) && !Enum.TryParse(interactionRaw, out interaction))
                    interaction = InteractionType.None;

                res.Add(new Waypoint {
                    Position = new Vector3(
                        o["X"]?.Value<float>() ?? 0,
                        o["Y"]?.Value<float>() ?? 0,
                        o["Z"]?.Value<float>() ?? 0
                    ),
                    ZoneID = o["ZoneID"]?.Value<uint>() ?? 0,
                    Radius = o["Radius"]?.Value<float>() ?? 0,
                    InteractWithName = o["InteractWithName"]?.Value<string>() ?? "",
                    Movement = Enum.TryParse<Movement>(o["Movement"]?.Value<string>(), out var movement) ? movement : Movement.Normal,
                    InteractWithOID = o["InteractWithOID"]?.Value<uint>() ?? 0,
                    InteractWithPosition = new Vector3(
                        o["iX"]?.Value<float>() ?? 0,
                        o["iY"]?.Value<float>() ?? 0,
                        o["iZ"]?.Value<float>() ?? 0
                    ),
                    showInteractions = o["showInteractions"]?.Value<bool>() ?? false,
                    Interaction = interaction,
                    showWaits = o["showWaits"]?.Value<bool>() ?? false,
                    WaitTimeMs = o["WaitTimeMs"]?.Value<int>() ?? 0,
                    // 舊存檔沒有這個鍵 => (0,0)，與欄位預設相同，載入結果不變。
                    WaitTimeET = new Vector2(
                        o["WaitTimeET"]?["X"]?.Value<float>() ?? 0,
                        o["WaitTimeET"]?["Y"]?.Value<float>() ?? 0
                    ),
                    WaitForCondition = Enum.TryParse<ConditionFlag>(o["WaitForCondition"]?.Value<string>(), out var condition) ? condition : ConditionFlag.None,
                    Pathfind = o["Pathfind"]?.Value<bool>() ?? false,
                    RouteName = o["RouteName"]?.Value<string>() ?? "",
                });
            }
        }
        catch (Exception) {
            truncated = true;
            Service.Log.Error("Failed to load waypoints from JSON.");
        }
        return res;
    }

    public static List<string> GetGroups(GatherRouteDB gatherRouteDB, bool sort = false) {
        List<string> groups = ["Ungrouped"];
        for (var g = 0; g < gatherRouteDB.Routes.Count; g++) {
            if (string.IsNullOrEmpty(gatherRouteDB.Routes[g].Group))
                gatherRouteDB.Routes[g].Group = "Ungrouped";
            if (!groups.Contains(gatherRouteDB.Routes[g].Group))
                groups.Add(gatherRouteDB.Routes[g].Group);
        }
        if (sort)
            groups = [.. groups.OrderBy(i => i == "Ungrouped").ThenBy(i => i)];
        return groups;
    }

    public static void TryImport(GatherRouteDB routeDB) {
        try {
            var data = ImGui.GetClipboardText();
            (var isBase64, var json) = Utils.FromCompressedBase64(data);
            Route? import = null;
            List<string> filled = [];
            if (isBase64)
                import = ParseRoute(json, out filled);
            else if (Utils.IsJson(data))
                import = ParseRoute(data, out filled);
            if (import == null)
                return;
            if (filled.Count > 0)
                Service.ChatGui.Print($"[{Service.Interface.InternalName}] " + "The imported route had empty fields (??); they were filled with defaults.".Loc(string.Join(", ", filled)));

            // Unknown / obsolete waypoint keys are ignored by Newtonsoft (MissingMemberHandling.Ignore).
            if (import.Waypoints.Any(x => (x.Pathfind || x.Interaction == InteractionType.NodeScan) && !Service.Navmesh.IsEnabled))
                Service.ChatGui.Print($"[{Service.Interface.InternalName}] Imported route uses pathfinding, but vnavmesh is not installed. It's located on the same repo as {Service.Interface.InternalName} ({Plugin.Repo}).");

            routeDB.Routes.Add(import);
            routeDB.NotifyModified();
        }
        // 匯入鈕在 Draw 裡：任何格式錯（不只 JSON 語法錯，還有 GZip、型別不符）都在這裡收掉，不從 Draw 擲出。
        catch (Exception ex) {
            Service.ChatGui.PrintError($"Failed to import route: {ex.Message}");
            Service.Log.Error(ex, "Failed to import route");
        }
    }

    /// <summary>外部給的單條路線（剪貼簿、/visland exectemp、visland.StartRoute）唯一的讀入口；格式錯照樣擲例外。任何執行緒可呼叫，不碰聊天欄。</summary>
    /// <remarks>JSON 裡寫明 null 會蓋掉欄位預設值（名字為 null 搜尋時 NRE、航點為 null 開始時 NRE），所以在這裡補回預設，之後的碼不再判。</remarks>
    public static Route? ParseRoute(string json, out List<string> filled) {
        filled = [];
        var import = JsonConvert.DeserializeObject<Route>(json);
        if (import == null)
            return null;
        if (import.Name == null) { import.Name = "Imported route".Loc(); filled.Add("Name"); }
        if (import.Group == null) { import.Group = ""; filled.Add("Group"); }
        if (import.Waypoints == null) { import.Waypoints = []; filled.Add("Waypoints"); }
        if (import.Waypoints.RemoveAll(w => w == null) > 0)
            filled.Add("Waypoints[]");
        foreach (var w in import.Waypoints) {
            w.InteractWithName ??= "";
            w.RouteName ??= "";
        }
        if (filled.Count > 0)
            Service.Log.Information($"匯入的路線「{import.Name}」有空值欄位（{string.Join(", ", filled)}），已補預設值");
        return import;
    }
}

public static class WaypointExtensions {
    public static bool TryGetNextWaypoint(this GatherRouteDB.Waypoint waypoint, GatherRouteDB.Route route, bool loop, out GatherRouteDB.Waypoint? nextWaypoint) {
        var index = route.Waypoints.IndexOf(waypoint);
        if (index >= 0 && index < route.Waypoints.Count - 1) {
            nextWaypoint = route.Waypoints[index + 1];
            return true;
        }
        if (loop) {
            nextWaypoint = route.Waypoints.First();
            return true;
        }
        nextWaypoint = null;
        return false;
    }

    public static void AddWaypointsAfter(this GatherRouteDB.Waypoint waypoint, GatherRouteDB.Route route, List<GatherRouteDB.Waypoint> waypoints) {
        var index = route.Waypoints.IndexOf(waypoint);
        route.Waypoints.InsertRange(index + 1, waypoints);
    }

    public static bool IsLast(this GatherRouteDB.Waypoint waypoint, GatherRouteDB.Route route) => waypoint.Equals(route.Waypoints.Last());
}
