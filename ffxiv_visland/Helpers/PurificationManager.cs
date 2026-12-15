using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.Interop;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;

namespace visland.Helpers;

internal class PurificationManager {
    public static readonly InventoryType[] PlayerInventory =
    [
        InventoryType.Inventory1,
        InventoryType.Inventory2,
        InventoryType.Inventory3,
        InventoryType.Inventory4,
    ];

    private static DateTime _nextRetry;
    public static unsafe bool PurifyAllTask() {
        if (!QuestManager.IsQuestComplete(67633)) return true;
        if (CanPurifyAny()) {
            if (DateTime.Now < _nextRetry) return false;
            if (!AddonUtils.IsOccupied() && !Service.Condition[ConditionFlag.Occupied39]) {
                PurifyItem(GetPurifyableItems().First());
                _nextRetry = DateTime.Now.Add(TimeSpan.FromMilliseconds(500));
                return false;
            }

            _nextRetry = DateTime.Now.Add(TimeSpan.FromMilliseconds(500));
            return false;
        }
        return true;
    }

    public static unsafe void PurifyItem(Pointer<InventoryItem> item) {
        var agent = AgentPurify.Instance();
        if (agent == null) { Service.Log.Debug("AgentPurify is null"); return; }

        agent->ReduceItem(item);
        Service.Log.Debug($"Reducing [{item.Value->ItemId}] {item.Value->Container}/{item.Value->Slot}");
    }

    private static unsafe bool IsResultsOpen() => AddonUtils.TryGetAddonByName("PurifyResult", out var results) && results->IsVisible;

    public static bool ListenersActive;
    public static void EnableListeners() {
        if (!ListenersActive) {
            Service.Log.Debug("Enabling PurifyResult listeners");
            Service.AddonLifecycle.RegisterListener(AddonEvent.PreSetup, "PurifyResult", ResultsPreSetup);
            Service.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, "PurifyResult", ResultsSetup);
            ListenersActive = true;
        }
    }

    public static void DisableListeners() {
        if (ListenersActive) {
            Service.Log.Debug("Disabling PurifyResult listeners");
            Service.AddonLifecycle.UnregisterListener(ResultsPreSetup);
            Service.AddonLifecycle.UnregisterListener(ResultsSetup);
            ListenersActive = false;
            _handsOff = false;
        }
    }

    // 🔴 這是「在 PostSetup 處理常式裡直接按下去」的模組。AddonLifecycle 監聽器彼此之間的
    //    呼叫順序不可依賴,所以 AddonPressGuard 的 PostSetup 解除軌帶了同幀豁免
    //    (只清「不是這一幀才登記的」紀錄),否則守衛自己的 PostSetup 會把剛登記的紀錄清掉。
    private static void ResultsSetup(AddonEvent type, AddonArgs args) {
        var handsOff = _handsOff;
        _handsOff = false;
        if (!handsOff)
            AtkCallback.Fire(args.AddonName, false, "CloseResult", 0);
    }

    // PreSetup 與 PostSetup 在同一次 Setup 呼叫裡依序跑，這個旗標只活在兩者之間。
    private static bool _handsOff;

    private static void ResultsPreSetup(AddonEvent type, AddonArgs args)
        => _handsOff = YesAlreadyBother.PauseFor(args.AddonName, "PurifyResult", "PurifyResultAutomatic") == YesAlreadyBother.Outcome.HandsOff;

    // 精選任務沒解：PurifyAllTask 一進去就回「完成」，路線下一幀又排一次＝永遠走不到下一步，所以視同沒東西可精選。
    public static bool CanPurifyAny() => QuestManager.IsQuestComplete(67633) && GetPurifyableItems().Count > 0;

    public static unsafe List<Pointer<InventoryItem>> GetPurifyableItems() {
        List<Pointer<InventoryItem>> items = [];
        foreach (var inv in PlayerInventory) {
            var cont = InventoryManager.Instance()->GetInventoryContainer(inv);
            for (var i = 0; i < cont->Size; ++i)
                if (cont->GetInventorySlot(i)->Flags == InventoryItem.ItemFlags.Collectable && Item.GetRow(cont->GetInventorySlot(i)->ItemId)?.AetherialReduce > 0)
                    items.Add(cont->GetInventorySlot(i));
        }
        return items;
    }
}
