using Godot;

namespace STS2Mobile.Patches;

internal static class AndroidTriggerBindings
{
    // Godot 4.5.1's full-axis Android mappings turn a released 0..1 trigger
    // into 0.5. InputMap compares with >=, even when the strength is zero.
    private const float TriggerDeadzone = 0.55f;

    internal static void Configure(StringName left, StringName right)
    {
        // Newer games digitize raw_* in GodotControllerInputStrategy. Older
        // games bind the controller actions directly. Keep a single producer.
        ConfigureAxis("raw_left_trigger", JoyAxis.TriggerLeft);
        ConfigureAxis("raw_right_trigger", JoyAxis.TriggerRight);
        ConfigureAxis(left, JoyAxis.TriggerLeft);
        ConfigureAxis(right, JoyAxis.TriggerRight);
    }

    private static void ConfigureAxis(StringName action, JoyAxis axis)
    {
        if (!InputMap.HasAction(action) || InputMap.ActionGetDeadzone(action) > 0.5f)
            return;
        var events = InputMap.ActionGetEvents(action);
        if (events.Count == 1 && events[0] is InputEventJoypadMotion { Device: -1, AxisValue: > 0 } motion
            && motion.Axis == axis)
            InputMap.ActionSetDeadzone(action, TriggerDeadzone);
    }
}
