using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using STS2Mobile.Patches;

public partial class Main
{
    private async Task CheckMenuTouchScroll(Harmony harmony)
    {
        MainMenuTouchScrollPatches.Apply(harmony);
        var view = new SubViewport { Size = new Vector2I(360, 240), Disable3D = true, HandleInputLocally = true };
        AddChild(view);
        var menu = new NMainMenu();
        ActiveScreenContext.Instance.Current = menu;
        var box = new VBoxContainer { Name = "MainMenuTextButtons", Position = new(60, 60), Size = new(180, 150) };
        box.AddThemeConstantOverride("separation", 0);
        menu.AddChild(box);
        var rows = new NMainMenuTextButton[6];
        for (int i = 0; i < rows.Length; i++)
            rows[i] = new NMainMenuTextButton { CustomMinimumSize = new(180, 50), FocusMode = Control.FocusModeEnum.All };
        for (int i = 0; i < 3; i++) box.AddChild(rows[i]);
        view.AddChild(menu);

        void Touch(int y, bool down, int index = 0, int x = 135) =>
            view.PushInput(new InputEventScreenTouch { Index = index, Position = new(x, y), Pressed = down }, true);
        void Drag(int y, int index = 0, int x = 135) =>
            view.PushInput(new InputEventScreenDrag { Index = index, Position = new(x, y) }, true);
        void Mouse(int y, bool down, MouseButton button = MouseButton.Left) => view.PushInput(new InputEventMouseButton
        {
            Device = button == MouseButton.Left ? -1 : 0, Position = new(135, y), GlobalPosition = new(135, y),
            ButtonIndex = button, Pressed = down,
        }, true);
        // Godot dispatches the emulated mouse event before its touch counterpart.
        void Swipe(int from, int to)
        {
            Mouse(from, true);
            Touch(from, true);
            view.PushInput(new InputEventMouseMotion { Device = -1, Position = new(135, to), Relative = new(0, to - from) }, true);
            Drag(to);
            Mouse(to, false);
            Touch(to, false);
        }
        try
        {
            await Frame();
            Swipe(135, 100);
            Require(rows[0].GlobalPosition.Y == 60, "A list that fits must keep its native layout.");
            for (int i = 3; i < rows.Length; i++) box.AddChild(rows[i]);
            await Frame();
            MobileInputPolicyPatches.PeripheralMode = true;
            Swipe(135, 95);
            Require(rows[0].GlobalPosition.Y == 60, "PC mode must not capture finger scrolling.");
            Mouse(95, true, MouseButton.WheelDown);
            Mouse(95, false, MouseButton.WheelDown);
            Require(rows[0].GlobalPosition.Y == 20, "PC mode must preserve physical wheel scrolling.");
            rows[5].GrabFocus();
            Require(rows[5].GetGlobalRect().End.Y == 240, "PC mode must keep directional focus visible.");
            rows[0].GrabFocus();
            Mouse(95, true, MouseButton.WheelUp);
            Mouse(95, false, MouseButton.WheelUp);
            Mouse(95, true, MouseButton.WheelUp);
            Mouse(95, false, MouseButton.WheelUp);
            MobileInputPolicyPatches.PeripheralMode = false;
            int before = rows[1].Clicks;
            Swipe(135, 138);
            Require(rows[1].Clicks == before + 1 && rows[0].GlobalPosition.Y == 60, "Tap jitter must still select once.");
            Swipe(135, 95);
            Require(rows[1].Clicks == before + 1 && rows[0].GlobalPosition.Y == 20,
                "A row moving with the finger must not fire on mouse-up or move twice.");
            Require(rows[1].SelfModulate.A == 1, "The dragged row must not stay dimmed after release.");
            Mouse(95, true);
            Touch(95, true);
            view.PushInput(new InputEventMouseButton { Device = -1, Canceled = true, ButtonIndex = MouseButton.Left,
                Position = new(135, 95), GlobalPosition = new(135, 95) }, true);
            view.PushInput(new InputEventScreenTouch { Canceled = true, Position = new(135, 95) }, true);
            Require(rows[1].Clicks == before + 1 && rows[1].SelfModulate.A == 1, "A cancelled press must not select a row.");
            Mouse(95, true, MouseButton.WheelDown);
            Mouse(95, false, MouseButton.WheelDown);
            Require(rows[0].GlobalPosition.Y == -20, "A physical wheel notch must still scroll once.");
            Swipe(100, -120);
            Require(rows[5].GetGlobalRect().End.Y == 240, "Drag outside the list must clamp at its last row.");
            Swipe(215, 195);
            Require(rows[5].Clicks == 0, "An outward swipe at the limit must not activate the last row.");
            Swipe(115, 270);
            Require(rows[0].GlobalPosition.Y == 60, "Reverse drag must reach the original top.");
            Touch(135, true);
            Touch(160, true, 2);
            Drag(80, 2);
            Touch(80, false, 2);
            Drag(130, x: 180);
            Touch(130, false, x: 180);
            Touch(135, true, x: 320);
            Drag(90);
            Touch(90, false);
            Require(rows[0].GlobalPosition.Y == 60, "Secondary contacts, horizontal motion and outside origins must not scroll.");
            Touch(135, true);
            box.Hide();
            box.Show();
            Drag(80);
            Touch(80, false);
            await Frame();
            Require(rows[0].GlobalPosition.Y == 60, "Hiding the menu must cancel pointer capture.");
            NGame.Instance.Transition.InTransition = true;
            Swipe(135, 100);
            NGame.Instance.Transition.InTransition = false;
            ActiveScreenContext.Instance.Current = null;
            Swipe(135, 100);
            ActiveScreenContext.Instance.Current = menu;
            Require(rows[0].GlobalPosition.Y == 60, "A transition or modal must own input over the menu.");
            rows[5].GrabFocus();
            Require(rows[5].GetGlobalRect().End.Y == 240, "Directional focus must reveal an offscreen item.");
            box.QueueSort();
            await Frame();
            Require(rows[5].GetGlobalRect().End.Y == 240, "Native layout must not compound or lose the current scroll.");
            view.Size = new Vector2I(360, 400);
            await Frame();
            Require(rows[0].GlobalPosition.Y == 60, "A larger viewport must return a fitting list to its native positions.");
            view.Size = new Vector2I(360, 240);
            await Frame();
            Swipe(135, 95);
            Require(rows[0].GlobalPosition.Y == 20, "Shrinking the viewport must restore scrolling.");
            for (int i = 3; i < rows.Length; i++) rows[i].Hide();
            await Frame();
            Require(rows[0].GlobalPosition.Y == 60, "Hiding extra entries must restore the unscrolled layout.");
            menu.Free();

            foreach (bool wheelOnly in new[] { false, true })
            {
                menu = new NMainMenu();
                ActiveScreenContext.Instance.Current = menu;
                var host = new ScrollingMenu { Name = "MainMenuTextButtons", WheelOnly = wheelOnly,
                    Position = new(60, 20), Size = new(220, 230), Scale = new(0.8f, 0.8f), ClipContents = true };
                menu.AddChild(host);
                view.AddChild(menu);
                var item = new NMainMenuTextButton { Size = new(200, 100), Position = new(10, 80), Scale = new(0.9f, 0.9f) };
                host.AddChild(item);
                Swipe(135, 103);
                Require(item.Clicks == 0 && Mathf.IsEqualApprox(item.Position.Y, 40),
                    "A scaled custom menu must get a single local pan or wheel step, not a second layout.");
                Swipe(90, 90);
                Require(item.Clicks == 1, "A fresh tap must work immediately after a scroll.");
                view.RemoveChild(menu);
                view.AddChild(menu);
                Swipe(90, 122);
                Require(Mathf.IsEqualApprox(item.Position.Y, 80), "Re-entry must bind each injected item exactly once.");
                Swipe(190, 158);
                Require(Mathf.IsEqualApprox(item.Position.Y, 40), "A gesture starting on the host between buttons must also scroll.");
                menu.Free();
            }
            GD.Print("PASS: native menu touch, taps, wheel, overflow, focus, capture, scaled pan and wheel-only hosts.");
        }
        finally
        {
            ActiveScreenContext.Instance.Current = null;
            NGame.Instance.Transition.InTransition = false;
            view.Free();
        }
    }
}

namespace STS2Mobile.Patches
{
    internal static class MobileInputPolicyPatches
    {
        internal static bool PeripheralMode;
    }
}
// Managed button and mod input contracts only; Godot owns layout, hit testing,
// event propagation, mouse capture, focus, transforms and scene transitions.
public partial class ScrollingMenu : Control
{
    public bool WheelOnly;
    public override void _GuiInput(InputEvent input)
    {
        if (WheelOnly && input is InputEventPanGesture) return;
        float delta = ScrollHelper.GetDragForScrollEvent(input);
        if (delta == 0) return;
        GetChild<Control>(0).Position += Vector2.Down * delta;
        AcceptEvent();
    }
}

namespace MegaCrit.Sts2.Core.Nodes.GodotExtensions
{
    public partial class NClickableControl : Control
    {
        private bool _isPressed;
        public int Clicks;
        public override void _GuiInput(InputEvent input)
        {
            if (input is not InputEventMouseButton { ButtonIndex: MouseButton.Left } mouse) return;
            if (!mouse.Pressed && _isPressed && new Rect2(Vector2.Zero, Size).HasPoint(mouse.Position))
            {
                SelfModulate = Colors.White;
                Clicks++;
            }
            _isPressed = mouse.Pressed;
            if (_isPressed) SelfModulate = new Color(1, 1, 1, 0.5f);
        }
    }
}

namespace MegaCrit.Sts2.Core.Nodes.Screens.MainMenu
{
    public partial class NMainMenuTextButton : NClickableControl
    {
        private void AnimRelease() => SelfModulate = Colors.White;
    }
}

namespace MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext
{
    public sealed class ActiveScreenContext
    {
        public static ActiveScreenContext Instance { get; } = new();
        public NMainMenu Current;
        public event System.Action Updated;
        public void Update() => Updated?.Invoke();
        public bool IsCurrent(NMainMenu menu) => menu == Current;
    }
}

namespace MegaCrit.Sts2.Core.Helpers
{
    public static class ScrollHelper
    {
        public static float GetDragForScrollEvent(InputEvent input) => input switch
        {
            InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp } => 40,
            InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelDown } => -40,
            InputEventPanGesture pan => -pan.Delta.Y * 50,
            _ => 0,
        };
    }
}
