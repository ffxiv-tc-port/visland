using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;

namespace visland.Helpers;

/// <summary>缺料總表、農場、屯貨倉庫共用的狀態色：「缺口」與「不知道」在各視窗必須長得一樣。</summary>
public static class StatusText {
    public const uint ColShortage = 0xff4f53d9; // ABGR:紅
    public const uint ColUnknown = 0xff909090;  // 灰:代表「不知道」,不是 0

    /// <summary>灰字一行；呼叫端緊接著判 <c>IsItemHovered</c> 仍指向這一行。</summary>
    public static void Unknown(string text) {
        using (ImRaii.PushColor(ImGuiCol.Text, ColUnknown))
            ImGui.TextUnformatted(text);
    }
}
