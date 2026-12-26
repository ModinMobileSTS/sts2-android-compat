extends Node

const DEBUG_MENU_SCENE := "res://addons/debug_menu/debug_menu.tscn"

var overlay_mode := "full"
var _menu: CanvasLayer
var render_target_size := Vector2i.ZERO:
	set(value):
		render_target_size = value
		if overlay_mode == "full" and is_instance_valid(_menu):
			_menu.set("render_target_size", value)

func _ready() -> void:
	process_mode = Node.PROCESS_MODE_ALWAYS
	_install_menu.call_deferred()

func _install_menu() -> void:
	if _menu != null and is_instance_valid(_menu):
		return
	var packed := load(DEBUG_MENU_SCENE)
	if packed == null:
		push_warning("STS2 debug menu scene missing: %s" % DEBUG_MENU_SCENE)
		return
	_menu = packed.instantiate()
	_menu.name = "STS2DebugMenu"
	_menu.set("overlay_mode", overlay_mode)
	if overlay_mode == "full":
		_menu.set("render_target_size", render_target_size)
	add_child(_menu)
	if overlay_mode == "full":
		_menu.set("style", 2)
