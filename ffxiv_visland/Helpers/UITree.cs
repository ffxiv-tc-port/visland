using Dalamud.Bindings.ImGui;
using System;
using System.Collections.Generic;

namespace visland.Helpers;

public class UITree {
    public struct NodeProperties(string text, bool leaf = false, uint color = 0xffffffff) {
        public string Text = text;
        public bool Leaf = leaf;
        public uint Color = color;
    }

    private uint _selectedID;

    // contains 0 elements (if node is closed) or single null (if node is opened)
    // expected usage is 'foreach (_ in Node(...)) { draw subnodes... }'
    public NodeScope Node(string text, bool leaf = false, uint color = 0xffffffff, Action? contextMenu = null, Action? doubleClick = null, Action? select = null)
        => new(this, text, leaf, color, contextMenu, doubleClick, select);

    // 不配置的 foreach 對象，順序與舊的 yield 版相同：第一次 MoveNext 才畫節點，迴圈結束那次才 TreePop／PopID。
    // 刻意不寫 Dispose：舊版迭代器沒有 finally，主體擲例外時同樣不 Pop。
    public ref struct NodeScope {
        private readonly UITree _tree;
        private readonly string _text;
        private readonly bool _leaf;
        private readonly uint _color;
        private readonly Action? _contextMenu, _doubleClick, _select;
        private int _state;
        private bool _open;

        internal NodeScope(UITree tree, string text, bool leaf, uint color, Action? contextMenu, Action? doubleClick, Action? select) {
            _tree = tree;
            _text = text;
            _leaf = leaf;
            _color = color;
            _contextMenu = contextMenu;
            _doubleClick = doubleClick;
            _select = select;
        }

        public readonly NodeScope GetEnumerator() => this;
        public readonly object? Current => null;

        public bool MoveNext() {
            if (_state == 0) {
                _open = _tree.RawNode(_text, _leaf, _color, _contextMenu, _doubleClick, _select);
                if (_open && !_leaf) {
                    _state = 1;
                    return true;
                }
            }
            else if (_state != 1) {
                return false;
            }
            _state = 2;
            if (_open)
                ImGui.TreePop();
            ImGui.PopID();
            return false;
        }
    }

    // draw a node for each element in collection
    public IEnumerable<T> Nodes<T>(IEnumerable<T> collection, Func<T, NodeProperties> map, Action<T>? contextMenu = null, Action<T>? doubleClick = null, Action<T>? select = null) {
        foreach (var t in collection) {
            var props = map(t);
            if (RawNode(props.Text, props.Leaf, props.Color, contextMenu != null ? () => contextMenu(t) : null, doubleClick != null ? () => doubleClick(t) : null, select != null ? () => select(t) : null)) {
                if (!props.Leaf)
                    yield return t;
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
    }

    public void LeafNode(string text, uint color = 0xffffffff, Action? contextMenu = null, Action? doubleClick = null, Action? select = null) {
        if (RawNode(text, true, color, contextMenu, doubleClick, select))
            ImGui.TreePop();
        ImGui.PopID();
    }

    // draw leaf nodes for each element in collection
    public void LeafNodes<T>(IEnumerable<T> collection, Func<T, string> map, Action<T>? contextMenu = null, Action<T>? doubleClick = null, Action<T>? select = null) {
        foreach (var t in collection) {
            if (RawNode(map(t), true, 0xffffffff, contextMenu != null ? () => contextMenu(t) : null, doubleClick != null ? () => doubleClick(t) : null, select != null ? () => select(t) : null))
                ImGui.TreePop();
            ImGui.PopID();
        }
    }

    // handle selection & id scopes
    private bool RawNode(string text, bool leaf, uint color, Action? contextMenu, Action? doubleClick, Action? select) {
        var id = ImGui.GetID(text);
        var flags = ImGuiTreeNodeFlags.None;
        if (id == _selectedID)
            flags |= ImGuiTreeNodeFlags.Selected;
        if (leaf)
            flags |= ImGuiTreeNodeFlags.Leaf;

        ImGui.PushID((int)id);
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        var open = ImGui.TreeNodeEx(text, flags);
        ImGui.PopStyleColor();
        if (ImGui.IsItemClicked(ImGuiMouseButton.Left)) {
            _selectedID = id;
            select?.Invoke();
        }
        if (doubleClick != null && ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
            doubleClick();
        if (contextMenu != null && ImGui.BeginPopupContextItem($"ctx_{id}")) {
            contextMenu();
            ImGui.EndPopup();
        }
        return open;
    }
}
