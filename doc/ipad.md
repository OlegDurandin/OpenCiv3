# OpenCiv3 on iPad

This experimental build targets a physical iPad in landscape orientation. It starts with the standalone OpenCiv3 art and rules. You can optionally transfer media from a local Civilization III Complete installation. The in-game encyclopedia uses generated statistics when the original text is unavailable.

## Build on macOS

Use Xcode with the iOS SDK, .NET 8 and the .NET edition of [Godot 4.4.1](https://godotengine.org/download/archive/4.4.1-stable/). Initialize the repository submodules. Install the matching .NET export templates in Godot or extract `templates/ios.zip` from the official .NET template archive to `Exports/iPad/tools/ios.zip`.

From the repository root, run

```sh
git submodule update --init --recursive
export GODOT="$HOME/Applications/Godot_mono_4.4.1.app/Contents/MacOS/Godot"
bash scripts/build-ipad.sh
```

Set `GODOT` to the executable inside your installation. Set `DOTNET_ROOT` if your SDK is outside `~/.dotnet`. Optionally set `APPLE_TEAM_ID` in your shell before building. Keep credentials and provisioning profiles out of Git.

The script exports to a new directory, adds the loose Lua, Assets and Text folders required by System.IO, then checks an unsigned device build. Use the printed Xcode project path. The script also registers a single UIKit scene that hosts Godot’s window and forwards suspend and resume events. A direct Godot 4.4.1 export omits these files and the [scene lifecycle support required by current iPadOS builds](https://developer.apple.com/documentation/technotes/tn3187-migrating-to-the-uikit-scene-based-life-cycle). Godot needs a nonempty team value during export, so the script clears the temporary value or replaces it with your team before Xcode runs.

The Godot 4.4.1 .NET archive tested here contains an x86_64 simulator engine even though the framework directory mentions arm64. An arm64-only simulator cannot run that binary. The physical-device engine is arm64.

## Install on your iPad

1. Open the generated `OpenCiv3.xcodeproj`. In Xcode settings, sign in under **Apple Accounts**.
2. Connect and unlock your iPad, confirm trust if asked and follow Apple's [Developer Mode instructions](https://developer.apple.com/documentation/xcode/enabling-developer-mode-on-a-device).
3. Select the **OpenCiv3** target, then **Signing & Capabilities**. Enable automatic signing and select your **Personal Team**. If the bundle identifier is unavailable, choose your own unique identifier. Keep it the same for subsequent installs.
4. Choose the iPad as the run destination and press **⌘R**. For a [free personal team](https://developer.apple.com/help/account/basics/about-your-developer-account), repeat the install from the same project after the seven-day provisioning profile expires. Keep the existing app installed to preserve local saves.

## Refresh a personal installation

Save your game and unlock the connected iPad. Run this from the repository root with the same project and signing team as your original installation.

```sh
bash scripts/renew-ipad.sh YOUR_DEVICE_ID Exports/iPad/project.XXXXXXXX/OpenCiv3.xcodeproj
```

After the first successful install, use `bash scripts/renew-ipad.sh` without arguments. The last device, project path and bundle ID are stored under the ignored `Exports/iPad` directory. Add `--build-only` to check signing without updating the device. Xcode can reuse a still-valid profile. Check the printed expiry date. The script re-signs an existing export, so run the export step first if you need source changes.

## Transfer your Civilization III Complete media

Install OpenCiv3 first. Save your game, connect and unlock the iPad, then run these commands on the Mac from the repository root. Replace the example path and device ID. If you changed the bundle identifier in Xcode, add `--bundle YOUR_BUNDLE_ID`.

```sh
xcrun devicectl list devices
/usr/bin/python3 scripts/ipad-media.py "/path/to/Civilization III" --device YOUR_DEVICE_ID
```

The script stages about 1.6 GiB in a temporary directory on the Mac. It copies Art, Text and Sounds from the base game, Play the World and Conquests to `Documents/Civ3` inside the app, then copies `Conquests/conquests.biq`. It leaves settings and saves in place. The media stays outside the Xcode project and the repository.

Restart OpenCiv3 after the transfer. The first launch with imported media selects it automatically. Use the main menu to switch back to OpenCiv3 graphics. The app remembers your choice. If the initial transfer is interrupted, rerun the same command.

## Save and load

Choose **Save Game** to edit the suggested name or tap a previous save to reuse its name. **Suggest name** restores the name for the current turn. Tap **Save** above the keyboard. Replacing an existing file requires a second tap on **Replace save**. **Back** keeps the original and returns to the name field.

In **Load Game**, switch between **Manual saves**, **Autosaves** and **Civilization III**. Copy your own compatible `.sav` files into the app’s `Saves` folder in Files. The newest files appear first. Search the current tab by name or folder, tap a row, then tap **Load save**. Only manual saves in the top level of `Saves` are offered for replacement.

## Continue a game

Choose **Return to the main menu** in the game menu, then **Save and return to menu**. The app stays open. **Continue game** resumes the saved turn. If the checkpoint cannot be written, the game asks before discarding progress. Choose to keep playing to retry after an animation or AI turn.

On iPad, each campaign gets its own directory in `Saves/Auto`. Starting another game keeps the earlier directories. Opening an older turn creates a separate branch. The first turn and the configured number of recent turns are kept per campaign. Legacy autosaves remain in place.

During a player turn the app writes `Resume.json` on loss of focus, suspension or retirement to the menu. It skips unfinished animations and AI turns. With turn autosaves enabled it also replaces this file after queued orders finish, just before handing control to the AI. If the app is terminated during the AI turn, **Continue game** restores the player’s orders. Press **End Turn** again to replay the AI turn. Once the next turn is saved, that newer checkpoint takes precedence. Use **Load Game** to open a different turn or a manual save. Move old campaigns to another location in Files if space runs low.

If the latest checkpoint is missing or its JSON is unreadable, **Continue game** checks earlier checkpoints in that campaign, newest first. It reports the recovered turn and starts a separate branch, leaving the damaged files in place. It never substitutes another campaign, a manual save or an unrelated legacy turn. Missing scenario media and errors after deserialization still require manual attention.

## Scenarios

With Civilization III media enabled, choose **Load Scenario** to open a BIQ with a map. The Files app exposes the OpenCiv3 Documents directory under On My iPad. Copy a custom BIQ and its accompanying media directory to `Civ3/Conquests/Scenarios`. The built-in campaigns live in the adjacent `Conquests` folder. Use **Campaigns**, **Intro scenarios** or **Other scenarios** to switch lists. Search by the displayed title or the original filename. Tap a row, then **Set up scenario**.

To copy both scenario folders from your own Complete installation after the base media transfer, run

```sh
/usr/bin/python3 scripts/ipad-media.py "/path/to/Civilization III" --device YOUR_DEVICE_ID --scenarios-only
```

For a rules-only BIQ, choose the scenario, generate a world and select players. Special scenario mechanics such as plague may still be missing. Back up any edited files before reimporting folders with matching names.

## iPad power and redraw checks

Open **Preferences → Game** to sample the charge since the app became active or the charger was unplugged. After one minute the readout shows the starting and current percentages and elapsed minutes. Reopen Preferences to refresh it. Charging or leaving the foreground resets the interval. This measures the whole device, including display power. A development installation also shows the local expiry date and full hours remaining when the embedded profile supplies them.

While Battery saver is idle, roster counts and periodic empire totals refresh every three seconds. Changes to turn, treasury, research and other tracked fields still refresh the totals immediately.

The iPad status panel updates when the treasury, research, government, empire size or turn changes. Moving a citizen refreshes yields and status on the next draw. Changes without dedicated events are picked up every half second. Check that switching cities updates the visible area and closing the city removes the assignment overlay.

On iPad, **Preferences → Game → Battery saver (30 FPS)** is on by default. During a game it limits active play to 30 FPS and drops to 15 FPS after three quiet seconds. Touch, Pencil hover, keyboard input, camera movement, queued animations and AI turns restore the active limit. Turn the option off for the original active limit and 30 FPS at rest. Changes apply immediately and persist across games. A lower project cap is preserved. Leaving the game restores the original limit.

The minimap reuses its image and texture. New discoveries and turn changes trigger an immediate scan. Terrain changes without a UI notification can take up to half a second to appear. The main map reuses the visible tile list and retains terrain and fog draw commands between changes. Unit and route layers continue updating every frame.

For a device check, use a large explored map with the same zoom, brightness and save on both builds. Compare a stationary minute, a minute of scrolling and several AI turns in Instruments. Check a city before and after a citizen move, return to the map, then move a scout along a border. Check fog, roads, resource visibility and minimap bounds after movement. Record energy impact and peak memory separately from CPU time spent in draw callbacks.

### Late-game checks

* For an AI city with a corruption rank index of 10 or higher and food for only one or two more turns, check shared fields before starvation. Outside anarchy, the governor can pause growth in a neighboring city to feed both towns. The combined loss after waste and corruption must stay within one shield or one unit of commerce. Both towns must remain orderly. Human cities keep their assignments.
* For AI land movement, compare the actual tile sequence, including equal-cost detours, railroads and a destination blocked by another unit. A worker should retry a site after the obstruction leaves. The iPad search checks the destination first and reuses a cleared buffer for each route. Human orders and naval paths use the usual search.
* On the first turn after loading, compare destinations of settlers waiting for escorts. They can reuse terrain scores until a unit takes an action, but still choose in discovery order with individual distance penalties and current reservations. Check that a new city or newly explored land changes the next choice.
* For a campaign with excess AI settlers, track completed settlers, current orders and new cities by continent. The iPad AI allows one land expedition for a single town, two for two to four towns, then one more per three towns. Existing civilian units count even after loading clears their plans. Prepared overseas expeditions are handled separately. Check that a blocked land route stops recruitment and that reopening the route allows it again.
* A stranded settler can look up to three steps away for a site or eight for a friendly town. It rechecks the next step every turn. Large backlogs rotate through three groups. Check that a surplus settler joining a town restores the unit's population cost and that an escorted settler or a reserved landing keeps its orders. Older saves can diverge from desktop play once AI orders change.
* In peacetime, check that a nearby town without a garrison receives a single reserve over a known peaceful route. Its source should retain the strongest defender, at least two guards and enough military police. Compare empty towns after expansion and check the response to a newly closed border.
* Compare worker orders against active jobs, unassigned workers, roads and food shortages on each landmass. The AI counts work rates and other towns' orders. After the first local worker, it looks for useful work before spending another citizen. Existing workers can still improve spare ground and found colonies.
* When a resource spur competes with the last missing road tile outside a town, check that the AI closes the town gap first. Unknown, reserved or inaccessible gaps must leave other jobs available. Compare capital links, resource access and food deficits over multiple seeds. Workers can share improvement scores only while idle. Routes are checked separately for each worker.
* On iPad the AI records discoveries as units move and rebuilds current sight when a decision needs it or the movement phase ends. Check a unit revealing a target, a stack leaving a square, and a radar or outpost loss. Compare both visible tiles and their order when diagnosing a different AI decision.
* Regular unit animations upload a facing on first display. Test movement and combat in all eight directions, then a worker loop, a disband and a single-direction missile. The last death frame should remain visible until removal. A repeating worker should keep animating without blocking the next order.
* Load the same save three times after a large battle. Compare live texture memory at the same camera position. The 8 MiB limit applies to cached decoded FLIC pixels and palettes only. Uploaded frames are shared across units with the same art, action and facing and live with the game scene.
* Pan past several cities with stacked defenders. Select a different unit, fortify it, change city production and move a citizen. Check the top unit, city label, growth estimate and shield count after returning to the map. Yield changes without a dedicated event can take up to half a second to refresh.
* For a repeatable turn comparison, enable **Preserve Random Seed**, keep at least seven autosaves and load the same checkpoint on each build. Use a world that the AI players have explored too. Advance six turns with identical orders and replies. Time the first turn separately and record any waits for player input.
* Compare each pair of saved turns as JSON, including random state, units, production orders and explored tiles. iPad now writes compact UTF-8 JSON. Whitespace can differ from older saves. Check that the last checkpoint reloads and the next turn can finish.

## Touch controls

Tap **Map** above the minimap. **Pin center** stores an explored square in the current autosave campaign's `ipad-pins.txt` (up to 64 bookmarks). **Fronts** groups visible enemy stacks on adjacent tiles. **Events** keeps the last 64 location messages of this session. Tap a row to jump there without changing orders. Reopen **Map** and tap **Back** to return to the previous explored location.

A red **Map** button counts threatened cities. **Map → Threats** shows visible land attackers within two tiles and non-air bombardment units in range within that radius. This is proximity only. Roads, obstacles and remaining movement can affect when an attack is possible. Tap the city to inspect its garrison or the enemy row to locate the closest threat. The brief warning and event log do not move the camera or interrupt orders.

Open **Air orders** in a stack with ready aircraft. Pick a mission and tap aircraft to include or exclude them. Tap **Target**, then a highlighted square. Check the aircraft count before confirming. Rebasing uses available spaces at another base. Bombing requires visible enemy units or cities already at war. A second tap never launches a mission.

In negotiations tap gold on either side to enter or edit a payment. Clear and apply to remove it. Per-turn amounts show the full commitment. Compare offers keeps a snapshot of incoming terms or the first bid before a counteroffer. Save terms replaces the snapshot for this negotiation. Restoring it never sends an offer.

Tap a portrait in the city screen to see the resident's nationality and job. Choose an available specialist by name to switch directly. A red warning indicates a food deficit. Tap **Choose on map** to move this resident or put a specialist back to work. Free tiles have green outlines. Tap one to see its yields and compare it with the current tile. The selection turns gold. Only **Assign** moves the resident. **Cancel** keeps their job and the governor setting. Specialists can also choose a free tile from the list of coordinates and yields. Swipe the portraits sideways in a large city.

In the city screen, hold a worked tile for about a third of a second. Drag to a free tile to compare food, production and commerce. A food deficit is flagged in red. Release on the highlighted tile to move that particular resident and switch to manual assignment. Release over the source, an occupied tile or outside the map to cancel. A quick horizontal swipe still switches cities.

In **Cities → Select cities → Projects**, use **Copy a city's production plan** to take the active project and queue directly from another city. The source stays unchanged even when all cities are selected. **Future orders** replaces only the waiting list with the selected project or plan. **Clear future orders** removes that list. Both keep the current project and its shields. Review the counts and skipped cities before applying.

Tap **Work crew** from a worker card or stack. With no selection, all available workers on that tile participate. Select workers with **+** first to limit the crew. Choose a shared tile job or plan a road to a city. From a city you can also order roads throughout its current territory. Tap a site in the review to locate it. Work estimates exclude travel. Orders stop on an obstruction or loss of the destination. **Cancel road plan** leaves work already started on the current square intact. A road itinerary lasts for this play session. After reloading a save, the current job remains and you can select the destination again to plan the missing links.

Tap **Battle orders** in a stack or convoy to see visible enemies already at war. Choose a target and attack type, change the selection, then **Review** the sequence before committing. On the review page, tap a unit to move it up one place. Tap the stopping rule to stop after the first unit lost or, for direct attacks with odds, require at least 50% before every strike. The latter stops on unknown odds as well. Each percentage estimates victory against the current first defender, including possible retreat. It does not predict deaths or the outcome of the whole wave. Fortified amphibious passengers show attack strength when odds are unavailable. A wave stops when the tile is taken. Artillery stops when it runs out of eligible defenders and never switches from them to shelling a city. A direct city bombardment warns about damage before confirmation.

Tap a ready unit to select it. Tap it again on a tile by itself to clear selection and browse the map. This leaves the turn open. On a shared tile, tap a ready unit in the list. Tapping a busy row shows its current order and highlights the unit. Use the separate action above **Cancel** to stop its route, wake it or interrupt automation. You can cancel the remaining route after a unit has spent its movement points. Workers ask before abandoning a job.

Tap **i** beside the selected unit portrait to inspect its location, orders, health and combat stats. From the card, center the map, start a move or inspect everyone on that tile. Opening the card leaves orders intact.

Tap the ready count above the minimap to find units anywhere in your civilization. The first number counts units ready for selection. The second counts all units, including passengers, with each army counted once. Filter by readiness, current orders, damage, workers or ships. Tap a ready unit to center the map and select it. Tapping another unit centers the map and opens its card without interrupting orders. **Back to unit list** restores your filter and scroll position.

Open **City defense** from **Map → Threats** or the stack in a friendly city. Review the garrison and fortify selected available defenders. Tap a nearby reserve, then **Send help** to move that unit into the city. Only adjacent, unassigned land defenders outside other cities are offered. The normal movement cost and zone of control rules apply.

In **Units → Group orders**, pick an order for units in the current filter, then select individuals, whole types or all eligible units. **Review** lists the exact recipients before **Apply**. Fortify, sentry (all or enemies only), skip and automate workers use available units. Wake only releases fortified units and sentries, leaving routes, work and automation intact. If any recipient is no longer eligible the entire order is cancelled. Enemy-only sentry is also available in box selection.

In the unit list, **Upgrades** uses the current filter. Tap individual units or a unit type heading. **Within budget** selects affordable upgrades in display order, skipping any that exceed the remaining gold. Check the cost and remaining treasury, then tap **Review → Upgrade**. If the order has become invalid, the whole batch is cancelled before spending any gold.

Tap **Units → Armies** to see your armies and military leaders. Tap **On map** to find them. A leader in a friendly city can create an army if your civilization can support it. This consumes the leader. Tap an army in a friendly city and mark available combat units to preview the new health, capacity and speed. **Suggest reinforcements** keeps manual picks and fills remaining slots in the preview by attack, defense or speed. Check the resulting speed and health, then adjust the selection. A warning appears if new recruits would slow down an existing formation. **Review → Reinforce** adds the selected units. Under the standard rules they cannot leave the army.

Tap **Units → Convoys** to inspect ships and passengers grouped by location. **Embark** lets you select troops or fill the available berths. In port, tap a transport first to pick a specific ship. At sea, troops board from adjacent shores using their normal movement. Check the ship numbers before confirming. **Disembark** in a friendly port lets you unload just the passengers you select.

Tap **Convoy** on the selected ship's orders bar to go straight to the ships on its tile. **Convoy orders** is also available on a ship's card or a stack on the map. After boarding or unloading in port, the list updates in place. Tap **Plot course** to review the ships, remove any that should stay behind and add escorts. Tap **Plot course** again to choose a destination. Ships in a group stop together when the slowest runs out of moves. **Cancel group route** stops the remaining journey without unloading passengers.

At sea, tap **Disembark**, mark the passengers and tap **Choose shore**. Numbered markers show adjacent visible land that every selected passenger can enter without attacking. Tap a number to see the terrain and coordinates, then tap **Land** to confirm. **Back** preserves your selection. Landing costs movement and can draw zone of control fire.

After founding a city, tap **Cities** above the minimap. The button also shows how many cities are in civil disorder. The list puts cities with alerts first and marks the capital with a star. Tap the left column to manage a city or the right column to edit its production queue. Reopening the list during the same turn restores the last filter and scroll position and refreshes the forecasts.

Tap **Select cities**, then tap either side of a row to mark it. **Select all** covers the current filter, including cities off screen. Switching filters clears the selection. Tap **Projects** to pick an order. Review the city list before tapping **Apply**. **+ Queue** appends the order. **Build now** changes the current project and keeps stored shields. Starting continuous production clears pending orders.

To reuse a queue, select one city and tap **Projects → Save queue as template**. Choose one of three local slots and confirm. The template includes the active project. In **Projects → Templates**, choose a template to append it or explicitly **Replace queue**. A city that cannot accept the entire template keeps its old orders. The preview lists skipped cities first and explains why. Templates stay on this iPad across games and are separate from the plan stored in a saved game.

**Alerts** includes starvation, civil disorder and resistance. **Growth limit** finds cities that need an aqueduct or hospital. **Empty queue** finds cities without an order after the current project. Continuous projects such as Wealth have no completion date and are excluded from this filter.

Filter a stack by readiness, military units or workers. Switching filters clears the selection. **Select all** includes only eligible units in the current filter and movement group. Select at least two to fortify, guard or skip a turn together. Each command requires support from every selected unit.

Use **+** beside two or more ready units, **Select type** for matching units or **Select all**, then **Move together**. Once you start a group, tapping a compatible row also toggles membership. In long lists, the group controls stay at the top and **Cancel** stays at the bottom while the unit rows scroll. In a port, pick a ship or a land unit first to select its group. The route must cross explored tiles that every member can enter without attacking, boarding or risking sinking. The group stops together when any member runs out of movement. Tap the stack and use **Cancel group route** to stop the whole group, or inspect a member and tap **Cancel route** to detach it. The group and remaining route survive saving and loading.

The bottom row shows up to five shortcuts for the selected unit. Units that can explore have **Explore** beside **Move**. Tap **More** for the other available orders, including worker automation and disbanding. Hold an order icon for half a second, then slide across the icons to compare orders. Lift to dismiss the preview. Only a short tap issues an order. On iPads with Apple Pencil hover, point at the icons without touching the screen to preview them. A Pencil contact works like a finger on devices that deliver it as a touch.

Tap **More** to open the extra orders above the shortcuts. Swipe vertically inside the grid to reach orders beyond the first six rows. Tap **Close** in the same spot to collapse them. A tap just below the button should also toggle the menu without starting a route on the map. Sliding off the button before lifting your finger cancels the tap.

Use **More → Edit shortcuts** to pin up to three orders per unit type on this iPad. Tap orders in the order you want them to appear, then tap **Apply**. **Move** and **Explore** keep the first positions when available. Choose **Reset** and **Apply** to restore the default order, or **Cancel** to discard changes.

Swipe left or right across the lower-right unit panel to select the next or previous ready unit. The gesture skips passengers and units that already have orders or have spent their movement. Tap **Stop exploring** above the unit list button to cancel automatic exploration. If several units are exploring, choose one by name and location. Stopping an order preserves movement already spent.

Under **Preferences → Units**, turn on **Skip AI movement animations** to shorten the wait between turns. This skips walking and running during computer turns. Combat and your own movements still play. The option is off by default.

With a compatible Apple Pencil, hover over a tile to see the unit, its civilization and your relationship. Enemies appear first with a red border. A number in parentheses shows additional visible units of that owner. Fog, concealed nationality, cargo and the rest of a foreign garrison remain hidden. The hint also shows terrain yields and known resources. If the selected unit can attack an adjacent target, the hint includes a combat forecast and any declaration of war warning. On the science screen, hover over a technology to preview its effects without changing research.

Double-tap the Pencil barrel to dismiss a pending destination, attack or rally point. This leaves previously issued orders intact. Squeeze Apple Pencil Pro over a visible tile for its context menu or tile information. Without a tip location, squeeze opens the selected unit card. Squeeze is inactive while choosing a target. These shortcuts require the respective gestures to be enabled in iPad settings.

Worker previews show the estimated work time and the tile's food, shields and commerce per turn before and after the improvement. These are tile yields under current conditions. They exclude one-time rewards and city-wide changes such as trade connections. The preview warns when an improvement replaces another or uses up the workers. Orders with unknown scripted effects show the work time only.

With a unit selected, tap an empty or enemy tile to preview the route and travel time. Use **Goto** first for a friendly occupied tile or city. Tap another tile to adjust the destination. On longer routes a gold ring marks the end of the current turn. Tap the target again for ordinary movement, boarding or unloading, or use the action button in the bottom bar. Attacks, bombardment and air missions require the action button. **Cancel** or a half-second hold on the map clears the preview. You can also tap the moving unit's starting tile to cancel its route preview.

Turquoise outlines show explored tiles reachable this turn by ordinary movement. Hold the selected unit for a third of a second and drag to preview a route, including onto a friendly stack. Releasing leaves the order pending. Drag back to the starting tile to cancel.

Red outlines mark adjacent targets you can attack. Amber outlines mark attacks that require declaring war. Tap a target to see the first defender, remaining health and the estimated chance of winning that fight. The attack and defense values show opening strengths with terrain and other modifiers. River crossings and fortified defenders are marked. A retreat counts as a loss for the retreating side. More defenders may still hold the tile after a victory. Tap **Attack** to proceed. A declaration of war still requires its own confirmation.

A magnifier shows the map under your finger while you drag a route. The reticle stays on the selected tile during slight movements along a diamond edge or when you lift your finger. Move farther inside the next tile to change the preview. To confirm a move by tapping again, start and finish the tap on the same destination.

Keep your finger near an edge to scroll the map. Moving closer to the edge speeds it up. Move back towards the middle to stop scrolling and fine-tune the destination. Release to leave the preview on screen.

Double-tap a friendly city to open it. Drag immediately to pan and pinch to zoom without confirming a move. Outside targeting mode, hold for half a second and release to open the context menu or inspect a tile.

Use **Advisors** in the upper left of an advisor screen to switch between all six reports. Tap column headings in Trade, Culture or Military to change the sort order. Trade lists the strategic resources and luxuries available to each city.

In Domestic, tap **+** or **−** to adjust science and entertainment in 10 percentage point steps. The report shows the resulting tax share, research time and net income. Red treasury text warns that the projected loss exceeds your reserves. **Cities** shows food surplus, usable shields with waste in parentheses, happy and unhappy workers, and the current project. **City finances** breaks down gold, science, entertainment, corruption and maintenance. Tap a heading to sort, then tap it again to reverse the order. **Alerts** filters both views for hunger, resistance, disorder and cities with more unhappy than happy workers. The map's city list also flags unrest risk.

When a discovery or a trade unlocks a government, the Domestic Advisor offers a revolution. **Not now** leaves your government unchanged. Use **Advisors → Domestic Advisor → Change government** later, including in an existing save. The advisor shows the maximum duration before you commit and the remaining turns during anarchy. Choose the new government when anarchy ends. A pending research choice follows that decision.

Tap a city name in Domestic, Trade or Culture to manage that city. Closing it returns to the same report and scroll position. Taking command of the garrison takes you to the map. In Military, tap a unit type to list only those units. Tap a unit to inspect it on the map without changing orders. **Back to unit list** restores that list over the report.

On the science screen choose **Research**, **+ Queue** or **Technology help**, then tap a technology. Help leaves the research queue unchanged. A half-second hold opens help from any mode. In Research and Queue modes, tapping a technology already known or from a later era also opens help.

Choose **Links** and tap a technology to trace dependencies in the displayed era. The star marks the target, left arrows mark outstanding prerequisites, check marks show known prerequisites and right arrows show direct successors. Tap the target again to clear. This works even for future eras and leaves the research plan unchanged.

Tap **Research plan** to review the queue. The number includes the current project. Use the arrows to move future steps or **Remove** to drop a step. The first project stays in progress. To remove a prerequisite, remove the dependent steps first. **Apply** saves the draft and **Cancel** discards it.

In the Civilopedia, **Alphabet** lists the initials found in the current section. Use **All articles** for the full index and **Sections** for the main categories. Tap the icon or the title to read an entry. Back and forward restore your place in the list. **Search** filters all article titles as you type. It ignores case and treats Russian е and ё alike. Returning from a result restores the query and scroll position.

On the city map, swipe left for the next city or right for the previous one. Tap a worked tile to create a specialist, then tap their portrait to change jobs. Tap an available tile to assign a worker. Manual edits turn off the governor. Tap the city center for a one-time automatic assignment.

Swipe across the garrison portraits to scroll. Tap a ready unit to select it on the map. A busy unit shows its current order first. Tap the action to interrupt it or **Cancel** to keep the order and stay in the city. Tap **Garrison** to see all defenders and civilian units, choose a group or stop a group route. Units aboard transports and individual members of armies are excluded.

Tap **City view** while the production queue is open. The queue panel closes and the panorama opens with **Close** in the upper right. Close the panorama and reopen the queue to check that the active project and order sequence are unchanged.

Tap the project portrait in the city screen. **Build now** shows the next orders at the top. **+ Queue** scrolls to the first empty slot. Tap a queued project to replace it, move it up or down, or remove it. After removal, choosing a project appends it to the queue. Use **×** to close the panel and stay in the city. With orders pending, clearing the queue, loading a plan and switching to continuous production ask for confirmation.

Drag directly on rows to scroll lists, including city orders, production choices, advisor lists and long context menus. Drag the three lines on the right of a queued order to move it. Hold near the top or bottom of the list to scroll, or release outside the list to cancel. The active project keeps its shields and continuous production stays last. Use **Build now** to change the active project or **+ Queue** to append orders. Tap a numbered order to replace that slot. After replacing it, new choices go to the end of the queue. The **…** menu moves or removes orders and manages production plans.

In Foreign Affairs, select a civilization by portrait or from the list above the tabs. Swipe through long reports. **Open negotiations** starts talks with the selected civilization. **Compare offers** shows the treasury after each immediate exchange and the net gold payment per turn for the term of the deal.

On an incoming offer, tap **Deal details** to compare both sides, check total payments and see the treasury balance after the immediate exchange. **Back** returns to the offer without accepting or declining it.

On the trade screen, release on the same row to add or remove a term. Hold an offered gold amount for half a second to edit it. Dragging cancels the selection. Use the same gestures for Apple Pencil contacts delivered as touch events.
