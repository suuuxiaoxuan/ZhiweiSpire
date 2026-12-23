#nullable enable
using System;
using System.Linq;
using Godot;

namespace ZhiweiSpire;

// A local, non-focus-stealing strip. The pipe cannot send a choice on this UI.
// It does not pause a network game. The board is sampled again on approval.
internal sealed class ConfirmUi
{
    private CanvasLayer? layer;
    internal void Show(string label, Action<bool> decide)
    {
        if (Engine.GetMainLoop() is not SceneTree tree || label.Length > 128 ||
            label.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
            throw new InvalidOperationException();
        layer = new CanvasLayer { Layer = 110 };
        tree.Root.AddChild(layer);
        var strip = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        layer.AddChild(strip);
        strip.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopWide);
        strip.OffsetTop = 48;
        var panel = new PanelContainer();
        strip.AddChild(panel);
        var stack = new VBoxContainer();
        panel.AddChild(stack);
        var title = new Label { Text = "  本机助手提议 · 最多等 30 秒，仅确认这一张，局面变化则作废  ",
            HorizontalAlignment = HorizontalAlignment.Center };
        var detail = new Label { Text = "  " + label + "  ", HorizontalAlignment = HorizontalAlignment.Center };
        title.AddThemeFontSizeOverride("font_size", 17);
        detail.AddThemeFontSizeOverride("font_size", 23);
        stack.AddChild(title);
        stack.AddChild(detail);
        var actions = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        stack.AddChild(actions);
        var cancel = new Button { Text = "  不出  ", FocusMode = Control.FocusModeEnum.None };
        var confirm = new Button { Text = "  确认打出  ", FocusMode = Control.FocusModeEnum.None, Disabled = true };
        actions.AddChild(cancel);
        actions.AddChild(confirm);
        cancel.Pressed += () => decide(false);
        confirm.Pressed += () => {
            if (!confirm.Disabled && layer != null && tree.Root.HasFocus())
            {
                confirm.Disabled = true;
                decide(true);
            }
        };
        // Avoid turning an in-flight click into consent when the strip appears.
        tree.CreateTimer(0.55).Timeout += () => {
            if (layer != null && GodotObject.IsInstanceValid(confirm)) confirm.Disabled = false;
        };
    }

    internal void Close()
    {
        var root = layer;
        layer = null;
        if (root != null && GodotObject.IsInstanceValid(root)) root.QueueFree();
    }
}
