# Called by check-conquests-ui.sh. Use the file dialog's actual callback
# and the default side and difficulty selected by ScenarioSetup.
extends SceneTree

var map_ready := false
var ended := false
var finish := false
var turns := 0
var deadline := 0

func _initialize():
	finish = OS.get_cmdline_user_args().has("SCENARIO_FINISHED")
	deadline = Time.get_ticks_msec() + 90000
	node_added.connect(on_add)
	run.call_deferred()

func on_add(node):
	if node.has_signal("GameInitialized"):
		node.connect("GameInitialized", ready_map)
		node.connect("PlayerTurnEnd", func(): ended = true)
		node.connect("PlayerTurnStart", done)

func ready_map():
	map_ready = true
	print("SCENARIO_MAP_READY")
	if finish:
		current_scene.get_node("AnimationController").call("SetAnimationsEnabled", false)
	for i in range(10):
		await process_frame
	current_scene.call("OnPlayerEndTurn")

# Diplomacy can interrupt the computer turn, for example with a
# tribute demand. Confirm the dialog's default choice in this test game.
func _process(_delta):
	if Time.get_ticks_msec() > deadline:
		print("SCENARIO_TIMEOUT ", turns)
		quit(3)
		return false
	if ended and current_scene:
		var popup = current_scene.get_node_or_null("CanvasLayer/InteractablePopUpController")
		if popup and popup.is_visible_in_tree():
			var title: String = popup.get("headerLabel").text
			if finish and title in [tr("Game Over"), tr("You Win!")]:
				check_result(title)
				return false
			popup.call("OnConfirm")
		# Leave an incoming trade offer via the same action as Goodbye.
		var diplomacy = current_scene.get_node_or_null("CanvasLayer/Diplomacy")
		if diplomacy and diplomacy.is_visible_in_tree():
			diplomacy.hide()
	return false

# An eliminated player's entry has no victory type. Both endings must
# show a dialog and record the outcome for the selected civilization.
func check_result(title: String):
	var file := "res://HallOfFame.json"
	if not FileAccess.file_exists(file):
		quit(4)
		return
	var records = JSON.parse_string(FileAccess.get_file_as_string(file))
	if not (records is Array and records.size() == 1 and records[0] is Dictionary and turns > 0):
		quit(4)
		return
	var entry: Dictionary = records[0]
	if entry.get("Won") != (title == tr("You Win!")) or not entry.get("Civilization") or not entry.get("Year"):
		quit(5)
		return
	print("SCENARIO_FINISHED ", turns, " ", entry)
	finish_run()

# The dummy audio driver releases stopped streams on its next mix.
func finish_run():
	ended = false
	map_ready = false
	# Prevent pending turn notifications starting more audio during shutdown.
	current_scene.process_mode = Node.PROCESS_MODE_DISABLED
	for player in root.find_children("*", "AudioStreamPlayer", true, false):
		player.stop()
	await create_timer(0.5).timeout
	quit(0)

func done():
	if map_ready and ended:
		turns += 1
		deadline = Time.get_ticks_msec() + 90000
		if turns == 1:
			print("SCENARIO_FIRST_TURN")
		if not finish:
			finish_run.call_deferred()
			return
		if turns % 10 == 0:
			print("SCENARIO_TURN ", turns)
		for i in range(4):
			await process_frame
		if current_scene and current_scene.has_method("OnPlayerEndTurn"):
			current_scene.call("OnPlayerEndTurn")

func run():
	change_scene_to_file("res://UIElements/MainMenu/main_menu.tscn")
	await process_frame
	await process_frame
	current_scene.find_child("LoadScenario").emit_signal("pressed")
	var dialog = current_scene.get_node("LoadScenarioDialog")
	if not dialog.visible:
		quit(1)
		return
	dialog.emit_signal("file_selected", OS.get_cmdline_user_args()[0])
	await process_frame
	await process_frame
	var bg = current_scene.get_node("Background")
	var button = bg.get_node("Confirm")
	var civs = bg.get_node("CenterContainer/PlayerListContainer")
	var levels = bg.get_node("DifficultyContainer")
	print("SCENARIO_OPTIONS ", civs.get_child_count(), " ", levels.get_child_count())
	if button.disabled or civs.get_child_count() == 0 or levels.get_child_count() == 0:
		quit(2)
		return
	button.emit_signal("pressed")
