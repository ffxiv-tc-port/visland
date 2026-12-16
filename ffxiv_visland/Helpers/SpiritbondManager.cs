using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System;

namespace visland.Helpers;

public static unsafe class SpiritbondManager {
    public static bool UseMateriaExtraction() => ActionManager.Instance()->UseAction(ActionType.GeneralAction, 14);
    public static ushort Weapon => InventoryManager.Instance()->GetInventoryContainer(InventoryType.EquippedItems)->Items[0].SpiritbondOrCollectability;
    public static ushort Offhand => InventoryManager.Instance()->GetInventoryContainer(InventoryType.EquippedItems)->Items[1].SpiritbondOrCollectability;
    public static ushort Helm => InventoryManager.Instance()->GetInventoryContainer(InventoryType.EquippedItems)->Items[2].SpiritbondOrCollectability;
    public static ushort Body => InventoryManager.Instance()->GetInventoryContainer(InventoryType.EquippedItems)->Items[3].SpiritbondOrCollectability;
    public static ushort Hands => InventoryManager.Instance()->GetInventoryContainer(InventoryType.EquippedItems)->Items[4].SpiritbondOrCollectability;
    public static ushort Legs => InventoryManager.Instance()->GetInventoryContainer(InventoryType.EquippedItems)->Items[6].SpiritbondOrCollectability;
    public static ushort Feet => InventoryManager.Instance()->GetInventoryContainer(InventoryType.EquippedItems)->Items[7].SpiritbondOrCollectability;
    public static ushort Earring => InventoryManager.Instance()->GetInventoryContainer(InventoryType.EquippedItems)->Items[8].SpiritbondOrCollectability;
    public static ushort Neck => InventoryManager.Instance()->GetInventoryContainer(InventoryType.EquippedItems)->Items[9].SpiritbondOrCollectability;
    public static ushort Wrist => InventoryManager.Instance()->GetInventoryContainer(InventoryType.EquippedItems)->Items[10].SpiritbondOrCollectability;
    public static ushort Ring1 => InventoryManager.Instance()->GetInventoryContainer(InventoryType.EquippedItems)->Items[11].SpiritbondOrCollectability;
    public static ushort Ring2 => InventoryManager.Instance()->GetInventoryContainer(InventoryType.EquippedItems)->Items[12].SpiritbondOrCollectability;

    public static bool IsSpiritbondReadyAny() {
        if (!QuestManager.IsQuestComplete(66174)) return false;

        if (Weapon == 10000) return true;
        if (Offhand == 10000) return true;
        if (Helm == 10000) return true;
        if (Body == 10000) return true;
        if (Hands == 10000) return true;
        if (Legs == 10000) return true;
        if (Feet == 10000) return true;
        if (Earring == 10000) return true;
        if (Neck == 10000) return true;
        if (Wrist == 10000) return true;
        if (Ring1 == 10000) return true;
        if (Ring2 == 10000) return true;

        return false;
    }

    public static bool IsMateriaMenuOpen() => Service.GameGui.GetAddonByName("Materialize", 1) != IntPtr.Zero;

    public static bool IsMateriaMenuDialogOpen() => Service.GameGui.GetAddonByName("MaterializeDialog", 1) != IntPtr.Zero;
    public static unsafe void OpenMateriaMenu() {
        if (Service.GameGui.GetAddonByName("Materialize", 1) == IntPtr.Zero)
            UseMateriaExtraction();
    }

    public static unsafe void CloseMateriaMenu() {
        var materialize = Service.GameGui.GetAddonByName("Materialize", 1);
        if (materialize != IntPtr.Zero) {
            // 🔴 通用動作 14 是 toggle:窗開著時這一下等於「關窗」。登記成「正在關閉」,
            //    否則「上一輪把窗關掉、這一輪對淡出中的它送 callback」那條路徑上,
            //    上一次的按下紀錄早就冷掉、擋不住。
            AddonPressGuard.MarkClosing("Materialize", materialize.Address);
            UseMateriaExtraction();
        }
    }

    public static bool ListenersActive;

    public static void EnableListeners() {
        if (ListenersActive)
            return;
        Service.AddonLifecycle.RegisterListener(AddonEvent.PreSetup, "MaterializeDialog", DialogPreSetup);
        Service.AddonLifecycle.RegisterListener(AddonEvent.PreFinalize, "MaterializeDialog", DialogPreFinalize);
        ListenersActive = true;
    }

    public static void DisableListeners() {
        if (!ListenersActive)
            return;
        Service.AddonLifecycle.UnregisterListener(DialogPreSetup);
        Service.AddonLifecycle.UnregisterListener(DialogPreFinalize);
        ListenersActive = false;
        _dialogHandsOff = false;
        _diagAddr = 0;
    }

    // 這一扇確認框 visland 不按（請 YesAlready 讓開失敗）；下一扇的 PreSetup 重新判。
    private static bool _dialogHandsOff;

    private static void DialogPreSetup(AddonEvent type, AddonArgs args) {
        // 只在 visland 自己的精製工作進行中才協調；使用者自己開的確認框照舊交給 YesAlready。
        var ours = Service.TaskManager.CurrentStepName == "ExtractMateria";
        _dialogHandsOff = ours
            && YesAlreadyBother.PauseFor(args.AddonName, "MaterializeDialog") == YesAlreadyBother.Outcome.HandsOff;
        _diagAddr = ours ? (nint)args.Addon.Address : 0;
        _diagOpenFrame = AddonPressGuard.Frame;
        _diagPressFrame = -1;
        _diagLines = 0;
        _diagStillOpenLogged = false;
        if (ours)
            DiagLog($"開窗（實例 0x{_diagAddr:X}）；{(_dialogHandsOff ? "YesAlready 讓開失敗，visland 不按" : "visland 會按")}");
    }

    private static void DialogPreFinalize(AddonEvent type, AddonArgs args) {
        if (_diagAddr == 0 || (nint)args.Addon.Address != _diagAddr)
            return;
        var now = AddonPressGuard.Frame;
        DiagLog(_diagPressFrame < 0
            ? $"收掉：開窗後 {now - _diagOpenFrame} 幀，visland 沒按過"
            : $"收掉：最後一次按下後 {now - _diagPressFrame} 幀（開窗後 {now - _diagOpenFrame} 幀）", final: true);
        _diagAddr = 0;
    }

    // 精製確認框的診斷：只寫 log、不影響按法；位址只做等值比較，欄位每次重查。一扇窗最多 DiagMaxLines 行。
    private const int DiagMaxLines = 6;
    private const int DiagStillOpenFrames = 30;
    private static nint _diagAddr;
    private static long _diagOpenFrame, _diagPressFrame = -1;
    private static int _diagLines;
    private static bool _diagStillOpenLogged;

    private static void DiagLog(string msg, bool final = false) {
        if (_diagLines >= DiagMaxLines && !final)
            return;
        _diagLines++;
        Service.Log.Information($"[精製確認框] {msg}{(_diagLines == DiagMaxLines ? "（這扇窗的診斷到此為止）" : "")}");
    }

    private static unsafe string DiagSnapshot(AtkUnitBase* addon) {
        if (addon == null)
            return "找不到視窗";
        var sb = new System.Text.StringBuilder($"IsVisible={addon->IsVisible} IsReady={addon->IsReady} AtkValues {addon->AtkValuesCount} 格");
        var values = addon->AtkValues;
        if (values == null)
            return sb.Append("（陣列為 null）").ToString();
        // 字串類只記型別：不解參考字串指標
        for (var i = 0; i < Math.Min(6, (int)addon->AtkValuesCount); ++i) {
            var v = values[i];
            sb.Append($" [{i}]{v.Type}=").Append(v.Type switch {
                FFXIVClientStructs.FFXIV.Component.GUI.ValueType.Int => v.Int.ToString(),
                FFXIVClientStructs.FFXIV.Component.GUI.ValueType.UInt => v.UInt.ToString(),
                FFXIVClientStructs.FFXIV.Component.GUI.ValueType.Bool => v.Bool.ToString(),
                _ => "-",
            });
        }
        return sb.ToString();
    }

    public static unsafe void ConfirmMateriaDialog() {
        if (_dialogHandsOff)
            return;
        // 快照在按下之前取：按下後視窗可能已進入關閉
        var addon = (AtkUnitBase*)Service.GameGui.GetAddonByName("MaterializeDialog", 1).Address;
        var tracked = _diagAddr != 0 && (nint)addon == _diagAddr;
        var now = AddonPressGuard.Frame;
        if (tracked && _diagPressFrame >= 0 && !_diagStillOpenLogged && now - _diagPressFrame >= DiagStillOpenFrames) {
            _diagStillOpenLogged = true;
            DiagLog($"按下後 {now - _diagPressFrame} 幀仍開著：{DiagSnapshot(addon)}");
        }
        var snapshot = tracked ? DiagSnapshot(addon) : null;
        var sent = false;
        try {
            sent = AtkCallback.Fire("MaterializeDialog", true, "Confirm", 0);
        }
        catch {
        }
        if (sent && snapshot != null) {
            DiagLog($"按下（開窗後 {now - _diagOpenFrame} 幀{(_diagPressFrame >= 0 ? $"，距上一次按下 {now - _diagPressFrame} 幀" : "")}）：{snapshot}");
            _diagPressFrame = now;
            _diagStillOpenLogged = false;
        }
    }

    private static DateTime _nextRetry;

    public static unsafe bool ExtractMateriaTask() {
        if (IsMateriaMenuOpen() && !IsSpiritbondReadyAny()) {
            if (DateTime.Now < _nextRetry) return false;
            CloseMateriaMenu();
            _nextRetry = DateTime.Now.Add(TimeSpan.FromMilliseconds(500));
            return false;
        }

        if (IsSpiritbondReadyAny()) {
            if (DateTime.Now < _nextRetry) return false;
            if (!IsMateriaMenuOpen()) {
                OpenMateriaMenu();
                _nextRetry = DateTime.Now.Add(TimeSpan.FromMilliseconds(500));
                return false;
            }

            if (IsMateriaMenuOpen() && !AddonUtils.IsOccupied()) {
                ExtractFirstMateria();
                _nextRetry = DateTime.Now.Add(TimeSpan.FromMilliseconds(500));
                return false;
            }

            _nextRetry = DateTime.Now.Add(TimeSpan.FromMilliseconds(500));
            return false;
        }

        return true;
    }

    public static unsafe void ExtractFirstMateria() {
        try {
            if (IsSpiritbondReadyAny()) {
                if (IsMateriaMenuDialogOpen()) {
                    ConfirmMateriaDialog();
                }
                else {
                    var materializePTR = Service.GameGui.GetAddonByName("Materialize", 1);
                    if (materializePTR == IntPtr.Zero)
                        return;

                    var materalizeWindow = (AtkUnitBase*)materializePTR.Address;
                    if (materalizeWindow == null)
                        return;

                    // 🔴 精製主視窗按一次抽一顆、窗留著(多次互動窗,逃生口 15 幀),但它也可能
                    //    正在被 CloseMateriaMenu 的 toggle 關掉。守衛擋下就這一輪不動作,
                    //    外層每 500ms 會再進來一次 —— 控制流與「視窗不在」完全相同。
                    if (!AddonPressGuard.TryBeginPress("Materialize", (nint)materalizeWindow, "ExtractFirst"))
                        return;

                    var values = stackalloc AtkValue[2];
                    values[0] = new() {
                        Type = FFXIVClientStructs.FFXIV.Component.GUI.ValueType.Int,
                        Int = 2,
                    };
                    values[1] = new() {
                        Type = FFXIVClientStructs.FFXIV.Component.GUI.ValueType.UInt,
                        UInt = 0,
                    };

                    materalizeWindow->FireCallback(1, values);
                }
            }
        }
        catch (Exception e) {
            Service.Log.Error(e, "Failed to extract materia");
        }
    }
}
