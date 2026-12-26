extends SceneTree

const Bootstrap := preload("res://addons/sts2_mobile_debug_menu/debug_menu_bootstrap.gd")
var failed := false

func _initialize() -> void:
	_run.call_deferred()

func _check(condition: bool, message: String) -> void:
	if not condition:
		push_error(message)
		failed = true

func _run() -> void:
	root.content_scale_mode = Window.CONTENT_SCALE_MODE_CANVAS_ITEMS
	root.content_scale_size = Vector2i(1920, 1080)
	var window := "Window: %d×%d" % [root.size.x, root.size.y]
	var bootstrap := Bootstrap.new()
	bootstrap.render_target_size = Vector2i(1600, 720)
	root.add_child(bootstrap)
	await process_frame
	var menu = bootstrap.get_node("STS2DebugMenu")
	_check(menu.settings.visible and menu.settings.text.contains("Render: 1600×720, " + window), menu.settings.text)
	# Combat, return to native, failed restore: none require a Window resize.
	menu.style = menu.Style.HIDDEN
	bootstrap.render_target_size = Vector2i(1920, 864)
	menu.style = menu.Style.VISIBLE_DETAILED
	_check(menu.settings.text.contains("Render: 1920×864, " + window), menu.settings.text)
	bootstrap.render_target_size = root.size
	_check(menu.settings.text.contains("Render: %d×%d, " % [root.size.x, root.size.y] + window), menu.settings.text)
	bootstrap.render_target_size = Vector2i.ZERO
	# Allow the renderer to service the initial hardware query before teardown.
	while menu.thread.is_alive():
		await process_frame
	_check(menu.settings.text.contains("Render: unknown, " + window), menu.settings.text)
	bootstrap.free()

	for mode in ["minimal", "compact"]:
		bootstrap = Bootstrap.new()
		bootstrap.overlay_mode = mode
		root.add_child(bootstrap)
		await process_frame
		menu = bootstrap.get_node("STS2DebugMenu")
		bootstrap.render_target_size = Vector2i(1600, 720)
		_check(not menu.settings.visible and not menu.thread.is_started(), mode + " enabled diagnostics")
		_check(menu.fps.is_visible_in_tree() and menu.fps_graph.is_visible_in_tree() == (mode == "compact"), mode + " FPS layout")
		bootstrap.free()
	if not failed:
		print("PASS: full render target changes, hidden/resumed overlay and lightweight FPS layouts")
	quit(1 if failed else 0)
