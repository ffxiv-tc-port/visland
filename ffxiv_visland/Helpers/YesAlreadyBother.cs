using Dalamud.Plugin.Ipc;
using System;
using System.Linq;

namespace visland.Helpers;

/// <summary>visland 自己要按的原生視窗，在它的 PreSetup 請 YesAlready 暫停會按同一扇窗的功能。</summary>
/// <remarks>🔴 兩個插件同一扇窗各按一次＝第二發打在關閉中的視窗上（攔不到的存取違規），而各插件的按鈕守衛只擋得住自己。
/// 契約：YesAlready 沒載入＝照常按；暫停成功或該功能本來就沒開（回 false）＝照常按；IPC 擲例外或未就緒＝這一扇不按，交給使用者或 YesAlready。
/// 只在 framework 執行緒呼叫（AddonLifecycle 回呼）。</remarks>
internal static class YesAlreadyBother {
    public enum Outcome {
        NotLoaded,
        Clear,
        HandsOff,
    }

    private const int PauseMs = 5000;
    private static ICallGateSubscriber<string, int, bool>? _pauseBother;

    public static Outcome PauseFor(string window, params string[] features) {
        if (!Service.Interface.InstalledPlugins.Any(p => p.InternalName == "YesAlready" && p.IsLoaded))
            return Outcome.NotLoaded;
        try {
            _pauseBother ??= Service.Interface.GetIpcSubscriber<string, int, bool>("YesAlready.PauseBother");
            foreach (var feature in features)
                _pauseBother.InvokeFunc(feature, PauseMs);
            return Outcome.Clear;
        }
        catch (Exception ex) {
            Service.Log.Information($"[YesAlready 協調] {window}：暫停 YesAlready 的 {string.Join("、", features)} 失敗（{ex.GetType().Name}: {ex.Message}），這一扇 visland 不按，交給你或 YesAlready。");
            return Outcome.HandsOff;
        }
    }
}
