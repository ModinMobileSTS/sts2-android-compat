using System.Threading.Tasks;
using Godot;
using STS2Mobile.Patches;

public partial class Main
{
    private async Task CheckControllerTriggers()
    {
        using StringName left = new("controller_left_trigger"), right = new("controller_right_trigger");
        using StringName rawLeft = new("raw_left_trigger"), rawRight = new("raw_right_trigger");
        InputMap.AddAction(left, 0.2f);
        InputMap.AddAction(right, 0.2f);
        try
        {
            foreach (var raw in new[] { false, true })
            {
                if (raw)
                {
                    InputMap.ActionEraseEvents(left);
                    InputMap.ActionEraseEvents(right);
                    InputMap.AddAction(rawLeft);
                    InputMap.AddAction(rawRight);
                }
                var lt = raw ? rawLeft : left;
                var rt = raw ? rawRight : right;
                InputMap.ActionAddEvent(lt, new InputEventJoypadMotion { Device = -1, Axis = JoyAxis.TriggerLeft, AxisValue = 1 });
                InputMap.ActionAddEvent(rt, new InputEventJoypadMotion { Device = -1, Axis = JoyAxis.TriggerRight, AxisValue = 1 });
                AndroidTriggerBindings.Configure(left, right);
                foreach (var rest in new[] { 0.5f, 0f })
                {
                    await Frame();
                    Motion(JoyAxis.TriggerLeft, 1);
                    Motion(JoyAxis.TriggerRight, 1);
                    Require(Input.IsActionJustPressed(lt) && Input.IsActionJustPressed(rt),
                        "Each squeeze must start both bindings again after neutral.");
                    if (raw)
                        Require(!Input.IsActionPressed(left) && !Input.IsActionPressed(right),
                            "Raw trigger input must not also fire the game's digital controller actions.");
                    await Frame();
                    Motion(JoyAxis.RightX, -1);
                    Motion(JoyAxis.RightY, 1);
                    Motion(JoyAxis.TriggerLeft, 0.8f);
                    Require(!Input.IsActionJustPressed(lt) && Input.IsActionPressed(lt) && Input.IsActionPressed(rt),
                        "Pressure changes and right-stick motion must leave both holds intact.");
                    Motion(JoyAxis.TriggerLeft, rest);
                    Require(Input.IsActionJustReleased(lt) && !Input.IsActionPressed(lt) && Input.IsActionPressed(rt),
                        "Releasing LT must not release RT, including at the Android midpoint.");
                    Motion(JoyAxis.TriggerRight, rest);
                    Require(Input.IsActionJustReleased(rt) && !Input.IsActionPressed(rt),
                        "RT must release for both full-axis and positive-half mappings.");
                }
            }
            InputMap.ActionSetDeadzone(rawLeft, 0.85f);
            InputMap.ActionEraseEvents(rawRight);
            InputMap.ActionAddEvent(rawRight, new InputEventJoypadMotion { Device = -1, Axis = JoyAxis.RightX, AxisValue = 1 });
            InputMap.ActionSetDeadzone(rawRight, 0.2f);
            AndroidTriggerBindings.Configure(left, right);
            Motion(JoyAxis.TriggerLeft, 0.7f);
            Motion(JoyAxis.RightX, 0.3f);
            Require(!Input.IsActionPressed(rawLeft) && Input.IsActionPressed(rawRight),
                "Keep stricter thresholds and non-trigger rebindings intact.");
            GD.Print("PASS: Android LT/RT direct and raw bindings, release, repeat, independent holds and custom mappings.");
        }
        finally
        {
            foreach (var action in new[] { left, right, rawLeft, rawRight })
                if (InputMap.HasAction(action)) InputMap.EraseAction(action);
        }

        static void Motion(JoyAxis axis, float value)
        {
            using var motion = new InputEventJoypadMotion { Device = 2, Axis = axis, AxisValue = value };
            Input.ParseInputEvent(motion);
            Input.FlushBufferedEvents();
        }
    }
}
