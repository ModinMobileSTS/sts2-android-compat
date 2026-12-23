using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;

namespace STS2Mobile.Patches;

// Keep MainMenuTextButtons and its direct children intact: the game and mods
// both look up buttons by path, and some mods replace the VBox before Ready.
internal sealed class MainMenuTouchScrollPatches
{
    private const float DragThreshold = 10f;
    private static readonly ConditionalWeakTable<Control, MainMenuTouchScrollPatches> Menus = new();
    private static readonly AccessTools.FieldRef<NClickableControl, bool> Pressed =
        AccessTools.FieldRefAccess<NClickableControl, bool>("_isPressed");
    private static readonly Action<NMainMenuTextButton> ReleaseVisual =
        AccessTools.DeclaredMethod(typeof(NMainMenuTextButton), "AnimRelease", Type.EmptyTypes)?.CreateDelegate<Action<NMainMenuTextButton>>();

    internal static void Apply(Harmony harmony) => PatchHelper.Patch(harmony, typeof(NMainMenu), "_Ready",
        postfix: PatchHelper.Method(typeof(MainMenuTouchScrollPatches), nameof(Ready)));

    private static void Ready(NMainMenu __instance)
    {
        if (!OS.HasFeature("mobile") && OS.GetName() != "Android") return;
        // Bind after all Ready postfixes have finished replacing/injecting controls.
        __instance.Connect(Node.SignalName.Ready, Callable.From(() =>
        {
            var host = __instance.GetNodeOrNull<Control>("MainMenuTextButtons");
            if (host == null || host is ScrollContainer) return;
            if (MobileInputPolicyPatches.PeripheralMode && !IsStockList(host)) return;
            Menus.GetValue(host, static buttons => new MainMenuTouchScrollPatches(buttons));
        }), (uint)GodotObject.ConnectFlags.OneShot);
    }

    private readonly Control _host;
    private readonly NMainMenu _menu;
    private readonly VBoxContainer _box;
    private readonly Dictionary<Control, Control.GuiInputEventHandler> _rows = new();
    private readonly Control _leftReticle, _rightReticle;
    private Rect2 _content, _view;
    private float _offset, _min, _max;
    private Control _source;
    private int _finger;
    private Vector2 _origin;
    private bool _dragging, _pressedOnDown;
    private InputEventPanGesture _pan;
    private float _panUnit;
    private InputEventMouseButton _wheel;
    private float _wheelRemainder;
    private bool _wheelOnly;

    private static bool IsStockList(Control host) => host.GetType() == typeof(VBoxContainer) && host.GetScript().VariantType == Variant.Type.Nil;

    private MainMenuTouchScrollPatches(Control host)
    {
        _host = host;
        _menu = host.GetParent<NMainMenu>();
        if (IsStockList(host))
        {
            _box = (VBoxContainer)host;
            _leftReticle = _menu.GetNodeOrNull<Control>("%ButtonReticleLeft");
            _rightReticle = _menu.GetNodeOrNull<Control>("%ButtonReticleRight");
            _box.SortChildren += Sorted;
            _box.ItemRectChanged += _box.QueueSort;
        }

        // A button with MouseFilter.Stop gets the whole gesture, not its parent.
        host.GuiInput += input => OnInput(host, input);
        host.ChildEnteredTree += AddRow;
        host.ChildExitingTree += RemoveRow;
        host.VisibilityChanged += Cancel;
        host.TreeEntered += Enter;
        host.TreeExiting += Exit;
        Enter();
        for (int i = 0, count = host.GetChildCount(); i < count; i++) AddRow(host.GetChild(i));
    }

    private void Enter()
    {
        _host.GetWindow().FocusExited += Cancel;
        if (_box == null) return;
        _host.GetViewport().GuiFocusChanged += Reveal;
        _host.GetViewport().SizeChanged += _box.QueueSort;
        _box.QueueSort();
    }

    private void Exit()
    {
        Cancel();
        _host.GetWindow().FocusExited -= Cancel;
        _pan?.Dispose();
        _pan = null;
        _wheel?.Dispose();
        _wheel = null;
        if (_box == null) return;
        _host.GetViewport().GuiFocusChanged -= Reveal;
        _host.GetViewport().SizeChanged -= _box.QueueSort;
    }

    private void AddRow(Node node)
    {
        if (node is not Control row || row.TopLevel) return;
        Control.GuiInputEventHandler handle = input => OnInput(row, input);
        _rows.Add(row, handle);
        row.GuiInput += handle;
    }

    private void RemoveRow(Node node)
    {
        if (node is not Control row || !_rows.Remove(row, out var handle)) return;
        if (row == _source) Cancel();
        row.GuiInput -= handle;
    }

    // SortChildren runs after the native VBox has laid out visible rows. Its
    // minimum size can grow *past* the screen, so Size isn't the scroll limit.
    private void Sorted()
    {
        if (!_box.IsVisibleInTree()) return;
        _view = _box.GetGlobalTransformWithCanvas().AffineInverse() * _box.GetViewportRect();
        _content = default;
        foreach (var row in _rows.Keys)
        {
            if (!row.Visible) continue;
            var rect = row.GetRect();
            _content = _content.HasArea() ? _content.Merge(rect) : rect;
        }
        _min = _content.HasArea() ? Math.Min(0, _view.End.Y - _content.End.Y) : 0;
        _max = _content.HasArea() ? Math.Max(0, _view.Position.Y - _content.Position.Y) : 0;
        var previous = _offset;
        _offset = Math.Clamp(previous, _min, _max);
        MoveRows(_offset, _offset - previous);
    }

    private void Reveal(Control focused)
    {
        if (_min == _max || focused == null || !_rows.ContainsKey(focused) || _source != null ||
            Input.IsMouseButtonPressed(MouseButton.Left)) return;
        var rect = focused.GetRect();
        if (rect.Position.Y < _view.Position.Y) ScrollBy(_view.Position.Y - rect.Position.Y);
        else if (rect.End.Y > _view.End.Y) ScrollBy(_view.End.Y - rect.End.Y);
    }

    private void ScrollBy(float delta)
    {
        var next = Math.Clamp(_offset + delta, _min, _max);
        MoveRows(next - _offset, next - _offset);
        _offset = next;
    }

    private void MoveRows(float rows, float reticles)
    {
        if (rows != 0)
            foreach (var row in _rows.Keys)
                if (row.Visible) row.Position += Vector2.Down * rows;
        // Focus markers are siblings of the VBox, not part of its layout.
        if (reticles == 0) return;
        var shift = _box.GetTransform().BasisXform(Vector2.Down * reticles);
        if (GodotObject.IsInstanceValid(_leftReticle)) _leftReticle.Position += shift;
        if (GodotObject.IsInstanceValid(_rightReticle)) _rightReticle.Position += shift;
    }

    private bool Active => _host.IsVisibleInTree() && NGame.Instance?.Transition?.InTransition != true &&
        ActiveScreenContext.Instance.IsCurrent(_menu);

    private Vector2 Local(Control source, Vector2 position) => source == _host ? position : source.GetTransform() * position;

    private bool InList(Control source, Vector2 point) => _box == null || (_min != _max &&
        (source != _host || _content.HasPoint(point - Vector2.Down * _offset)));

    private void OnInput(Control source, InputEvent input)
    {
        switch (input)
        {
            case InputEventScreenTouch touch when !MobileInputPolicyPatches.PeripheralMode:
                if (touch.Canceled || !touch.Pressed)
                {
                    if (_source == null || _finger != touch.Index) return;
                    if (touch.Canceled) Cancel();
                    else _source = null;
                    return;
                }
                if (_source != null || !Active) return;
                _origin = Local(source, touch.Position);
                if (!InList(source, _origin)) return;
                _finger = touch.Index;
                _source = source;
                _pressedOnDown = source is NClickableControl button && Pressed(button);
                _dragging = false;
                _wheelOnly = false;
                _wheelRemainder = 0;
                break;
            case InputEventScreenDrag drag when _source == source && drag.Index == _finger:
                if (!Active) { Cancel(); return; }
                if (source.GetViewport().IsInputHandled()) return;
                var point = Local(source, drag.Position);
                var delta = point - _origin;
                if (delta.Y == 0 || (!_dragging && (Math.Abs(delta.Y) < DragThreshold || Math.Abs(delta.Y) <= Math.Abs(delta.X)))) return;
                if (_box == null && !ForwardDrag(point, delta.Y)) return;
                if (!_dragging) CancelPress();
                _dragging = true;
                _origin = point;
                if (_box != null) ScrollBy(delta.Y);
                source.AcceptEvent();
                break;
            case InputEventMouseButton { Canceled: true, ButtonIndex: MouseButton.Left } when source == _source:
                Cancel();
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } mouse
                when _box != null && InList(source, Local(source, mouse.Position)) && Active:
                ScrollBy(ScrollHelper.GetDragForScrollEvent(mouse));
                source.AcceptEvent();
                break;
            case InputEventPanGesture pan when _box != null && InList(source, Local(source, pan.Position)) && Active:
                ScrollBy(ScrollHelper.GetDragForScrollEvent(pan));
                source.AcceptEvent();
                break;
        }
    }

    // Custom hosts (e.g. RitsuLib) own their clipping, bounds, press state and
    // animation. Call the host locally, never inject a second pointer stream.
    private bool ForwardDrag(Vector2 point, float distance)
    {
        if (_pan == null)
        {
            _pan = new InputEventPanGesture { Delta = Vector2.Up };
            _panUnit = ScrollHelper.GetDragForScrollEvent(_pan);
        }
        var viewport = _host.GetViewport();
        if (!_wheelOnly && _panUnit > 0)
        {
            _pan.Position = point;
            _pan.Delta = Vector2.Up * (distance / _panUnit);
            _host._GuiInput(_pan);
            if (viewport.IsInputHandled()) return true;
            if (_dragging) return false;
        }

        // Some replacements accept only discrete wheel presses. Commit one
        // notch at the threshold, then retain sub-notch travel across events.
        _wheelOnly = true;
        _wheel ??= new InputEventMouseButton { Device = -1, Pressed = true };
        _wheel.Position = point;
        _wheel.GlobalPosition = _host.GetGlobalTransformWithCanvas() * point;
        _wheel.ButtonIndex = distance > 0 ? MouseButton.WheelUp : MouseButton.WheelDown;
        float step = ScrollHelper.GetDragForScrollEvent(_wheel);
        if (step == 0) return false;
        if (!_dragging) _wheelRemainder = step - Math.Sign(step) * DragThreshold;
        _wheelRemainder += distance;
        while (_wheelRemainder / step >= 1)
        {
            _host._GuiInput(_wheel);
            if (!viewport.IsInputHandled()) return false;
            _wheelRemainder -= step;
        }
        return true;
    }

    private void CancelPress()
    {
        // Godot sends the emulated left release *before* ScreenTouch up. Disarm
        // the original press as soon as we commit, even at a scroll boundary.
        if (_source is NClickableControl button)
        {
            Pressed(button) = false;
            // Restore the label without invoking OnRelease or emitting Released.
            if (_pressedOnDown && button is NMainMenuTextButton text && text.IsVisibleInTree() && !text.IsQueuedForDeletion())
                ReleaseVisual?.Invoke(text);
        }
        else if (_source is BaseButton native) native.Notification((int)Control.NotificationScrollBegin);
    }

    private void Cancel()
    {
        if (_source == null) return;
        if (!_dragging) CancelPress();
        _source = null;
    }
}
