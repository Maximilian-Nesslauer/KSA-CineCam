# CineCam player guide

This page tells how to use the quick cameras, direct a take, record and capture, and set the keys. Back to the [README](../README.md).

## Quick cameras

1. Load a flight and select a vehicle. The mod needs a controlled vehicle near a planet or a moon. It does not work in the vehicle editor.
2. Open the window with the **CineCam** item of the **Mods** menu, or press the window key (**Insert** by default).
3. Stay on the **Quick** page and click a camera:

| Camera | What it does |
| --- | --- |
| **Flyby** | A fixed camera ahead of the vehicle. The vehicle flies past and the camera turns to follow it. **Next flyby** places a new point ahead of the vehicle. |
| **Chase** | Behind and above the vehicle along its direction of flight, with a level horizon. |
| **Orbit** | Circles the vehicle with a level horizon. |
| **Onboard** | A camera on a part of the vehicle that looks along the stack. **Previous part** and **Next part** pick the part. |
| **Ground tracker** | A long lens on the ground near the point under the vehicle. It follows the vehicle like a launch tracking camera. It works up to a limited range, and the page shows the range. |
| **Assembly** | Builds a copy of the vehicle piece by piece, as in an assembly building. An automatic camera opens close on the first parts, follows the piece that moves and the stack that it joins (a crane lift with the room above it), and ends on a three-quarter view of the whole vehicle. The real vehicle stays where it is and shows again at the end. To take over the camera, choose another quick camera, press **Stop** or change the camera mode of the game: the assembly plays on, and **Assembly** gives its camera back. **Build again** starts it once more, **End assembly** ends it under any camera. |

4. Change the settings of the camera below the buttons. Distances are in vehicle sizes, so the same value suits a small and a large vehicle. Under **Picture**, **Auto-zoom** keeps the vehicle at the same size in the picture, or you set the field of view yourself.
5. Under **Slow motion**, click 1x, 0.5x, 0.25x or 0.1x. The speed from before comes back when the quick camera stops.
6. Click **Stop** to give back the camera, the field of view and the sim speed. A take, a shot preview or a replay also stops the quick camera.
7. Under **Launch countdown**, pick 10, 30 or 60 seconds, pick the **Clock look** (the default is minimal) and click **Start** for a launch clock without a take. **Hold**, **Resume** and **Abort** control it, as do the countdown key and the console command `cinecam_countdown`. The clock goes to T+ when the engines light. It stands at the top of the screen, below the top gauges of the game, because the control panels of the game lie along the bottom edge. With **Start the engines at T-0** CineCam starts the engines itself at T-0, see [the launch countdown](#launch-countdown). A take or a replay ends this countdown, and a flight recording keeps its steps.
8. Under **Launch sequence**, click **Start sequence** for the whole launch in one click, see [the launch sequence](#launch-sequence).

For a planned sequence of cameras, use the **Editor** page.

![The Quick page with the orbit camera on the pad](images/quick-page.jpg)

![A flyby camera in orbit: the rocket passes the camera slowly above the Earth](images/flyby-orbit.jpg)

## Direct a take

A take is a shot list: the cameras of a flight, with the game speed and the stage actions. It is for a shot that you want to repeat, to time to the flight, or to record. Open the **Editor** page. With the replay turned on, a switch at the top chooses where the take runs: **Direct live** (the default) or **Record and replay**.

![The Editor page with a take and the timeline dock](images/editor-timeline.jpg)

### Make a take

1. Press **New take**, or pick **New take** at the end of the **Take** list when the file has a take already. The mod adds a take with one chase shot that suits any vehicle.
2. Fly the free camera to a good place. The shot needs a controlled vehicle in flight.
3. Press **Add key here** and pick what the camera does:
   - **Fixed**: stays at this place and looks in this direction.
   - **Track**: stays at this place and turns to follow the vehicle.
   - **Chase**: keeps this offset from the vehicle and follows it, with a level horizon.
   - **Orbit**: turns around the vehicle, starting from this place.
   - **Part mount**: is fixed to the vehicle at this place, like an onboard camera.
   - **Path point**: adds this place as a point of the selected path shot, or starts a new path shot here.
4. Or press **Add preset**. A preset is a shot that the mod sizes for your vehicle: **Tower cam**, **Ground tracker, long lens**, **Chase, low**, **Onboard, down the stack**, **Orbit reveal** and **Flyby**. The presets that stand at a fixed place use the place of the vehicle now, so they suit a shot that starts soon.
5. The new shot goes in after the selected shot. Press **Save** to keep the take. The old file stays as a `.bak` copy.

Above the take, one status line says the take, its state (**Ready**, **Running 12.0 s**, **Paused at 12.0 s** and so on) and the next thing to do. Its tooltip has the game speed, the vehicle and the checkpoint. Below it are the **Take** list and one row with **Start take**, **Dry run**, **Stop**, **Pause and edit**, **Save** and **Revert**; in a narrow window the run buttons use the short labels **Start** and **Pause**. A problem of the take shows as one line in plain words, for example "Shot 4: the length must be above 0 s and at most 3600 s." Click it to select that shot, speed key or action; its tooltip has the exact text of the file reader. The footer of the window shows the two most important states, and its tooltip lists all of them.

The Editor page has the tabs **Shots**, **Speed**, **Actions**, **Pause edit** and **Take setup**. A click on a row in **Shots** opens the fields of the shot below it, and a second click closes them. Most shots need no more than Add key here. Use the fields for fine work: the length, the field of view, the roll, a blend to the next shot, **Fit the vehicle** (keeps the vehicle at a share of the picture height, by its largest size or, with **Fit by** set to **Height**, by its height alone) and **Keep away from the sun**. **Preview shot** plays the selected shot on your vehicle without a change of the sim speed.

### Frames

A shot places its camera in a frame. The **Frame** field of a shot lists the choices that the shot type allows. Add key here picks a fitting frame for you. All lengths are in meters.

| Frame | The camera is placed relative to | Axes |
| --- | --- | --- |
| **World point** | A point on the ground that does not move. | +X up, +Y east, +Z north |
| **Vehicle** | The vehicle. The camera moves and turns with it. | +X to the nose, +Y right, +Z down |
| **Vehicle, horizon level** | The vehicle, but the horizon stays level when the vehicle turns. | +X away from the ground, +Y east, +Z north |
| **Vehicle, along flight** | The vehicle, turned with its direction of flight. A camera at +Z looks back along the path of the vehicle. | +X away from the ground, +Z along the flight |
| **Part** | A part of the vehicle (for a Part mount shot). Like Vehicle, with the origin at the part. | As Vehicle |

A take does not need a launch site. The mod picks the origin of the world point in this order:

1. The Landmark that the take or the file names (developer setting).
2. The anchor of the take. The first key that you make in a take without a Landmark stores the ground point under the vehicle as the anchor, so the next runs use the same place.
3. The Landmark nearest to the vehicle, within 2000 m.
4. The ground under the vehicle at that moment.

So a take works on the pad, in the air, at a landing and in orbit. A world point shot in orbit works, but the camera is then far from the vehicle, so use a vehicle frame there. If a named Landmark or an anchor cannot be found, the take does not start.

### The timeline dock

The timeline sits at the bottom of the screen while the window shows the **Editor** page and a take is selected, and always while a replay is open (see [Flight replay](replay.md#flight-replay-experimental)). Until you first click an item of the dock, the free part of the Camera row says how to use it. It has four rows: **Camera**, **Speed**, **Actions** and **Events**. The Events row is read only.

- **Click** a shot, a speed key or an action to select it. The window shows its fields.
- **Drag** the right edge of a shot to change its length. Drag a speed key or an action to move it. Only an item that starts at a time can move. An item that starts on an event has its time from the event.
- **Right click** a shot for **Duplicate**, **Delete**, **Cut** and **Blend**. A speed key or an action has **Duplicate** and **Delete**. These two wait until no take runs.
- **Mouse wheel** zooms. **Shift and the wheel**, or a drag on the ruler, scrolls. In a replay a drag on the ruler moves the replay instead.
- **Fit** shows the whole take. **Hide** hides the dock, and the **Timeline** button at the bottom shows it again.

A blend shows as a ramp at the start of a shot, and the play head shows the take time while a take runs. The times of the events come from the run that is going on, or from the last finished run of the take. When a reset or a stop ended that run early, the events after its end keep their times from the older runs. An event that no run has seen yet has an estimated time. The mod spaces such items evenly and draws them hatched or dashed, so run the take once to measure the events. In a replay every event time comes from the recording, so nothing is estimated.

### Start on an event

A shot, a speed key or an action starts **After** the one before, at a **Time** of the take, or on an **Event**. For an event, pick a name from **Pick event** and set a **Delay** in seconds after it. The window shows the events by plain names:

| Plain name | When it happens |
| --- | --- |
| **Ignition**, **Ignition 2** | The engines come on. The second ignition is, for example, the upper stage in a hot staging. |
| **Lift-off** | The vehicle has no ground contact any more. |
| **Burnout**, **Burnout 2** | All engines turn off after they ran. |
| **Stage 3** | Sequence 3 of the vehicle fired. |
| **Altitude 5 km** | The altitude reaches a value. Type `altitude:5000` in the event field. |
| **Speed 300 m/s** | The speed over the surface reaches a value. Type `speed:300`. |
| **Over ground 100 m** | The lowest corner of the part bounding box comes down to a height over the terrain or the sea, for a landing. Type `ground:100`. The vehicle must fly higher than that in the take first, so it does not come on the pad. |
| **Slow to 50 m/s** | The speed over the surface falls to a value after the vehicle flew faster. Type `slow:50`. |
| **Landed** | The vehicle touches the ground again after a lift-off. |
| **SOI change** | The vehicle enters the sphere of influence of another body. |
| **Apoapsis**, **Periapsis** | The vehicle passes the highest or lowest point of its orbit. |
| **Docked**, **Undocked** | A docking port connects or disconnects. The take follows the vehicle that the game gives the control to. |
| **Mark** | You pressed the mark key during the take, or during a flight recording. |
| **Dynamic pressure 20 kPa** | The dynamic pressure rises to a value. Type `q:20000` (pascals). |
| **Max Q** | The peak of the dynamic pressure. A live take finds it a few seconds after the peak, so start a shot before it with a negative delay. |
| **Gimbal at limit** | An engine gimbal reaches its deflection limit while an engine runs. |
| **Explosion** | A part or the whole vehicle blew up. |
| **Control lost**, **Control back** | The vehicle loses or gets back its control, for example when the probe core runs out of power or the crew left. |
| **Probe core reboot**, **Probe core failed** | A probe core reboots after a radiation upset, or fails. |
| **Probe power low**, **Life support low**, **Crew incapacitated** | The status light of a probe core shows low power, the life support forecast falls to low, or a kitten on board cannot act any more. |
| **Mission arrival** | The vehicle enters the sphere of influence of the destination of its mission. |
| **EVA**, **Boarding** | A kitten leaves the vehicle or boards it. The take stays on the vehicle while the kitten is out. |

A negative delay works only for altitude, speed, ground, slow, dynamic pressure and max Q events, which the mod can predict. The altitude, speed and dynamic pressure events come when the value rises to the target, and the ground and slow events when it falls to it. The **Take setup** tab shows the events that the mod sees on your vehicle live, so you can check them on the pad, with a second line for the flight state: control, probe cores, power, life support, crew, mission, gimbal deflection and dynamic pressure. [The shot file reference](shot-file.md#events) has the exact rules of each event.

### Run a take

1. Press **Start take**, or the start key (**Pause** by default). The take runs until its last shot ends. Press the key again, or **Stop**, to end it.
2. **Dry run** moves only the camera. It leaves the sim speed alone and writes nothing.
3. While a take records, the window is hidden so it is not in the video. Turn on **Keep this window open during a take** in Settings to keep it.
4. When the take ends, the camera mode, the field of view and the sim speed come back. If you change the camera mode yourself during a take, the take ends and leaves your mode alone.

The **Speed** tab has speed keys: each key ramps the sim speed to a target, for example 0.25x at the ignition and 1x after the lift-off. The game locks the throttle above 30x, so stay below that. The **Actions** tab can press the staging key at a time or an event, for example to release a fairing. This sends a real staging key, so use it with care. An action set to **Cue** changes nothing in the flight: it gives a name, for example `overlay-in`, to other mods at its time, so a telemetry overlay of another mod can come in at the lift-off. A cue also fires in a dry run, a replay and a render, and it has a row in the event log. A shot can have a **Name** too, which other mods and the event log get when the shot starts. See [Integration for other mods](integration.md).

### Pause and edit

Press the edit key (**End** by default) or **Pause and edit** while a take runs. The sim and the take clock stop, the camera is free, and the window opens with the **Pause edit** tab. A shot preview and an offline capture cannot be paused. The tab shows the current shot and these buttons:

| Button | Action |
| --- | --- |
| **Apply camera to this shot** | Writes the pose of the free camera into the shot, in the frame of the shot, together with the field of view. |
| **Add path point here** | Adds the camera as a point of the current path shot. On a fixed or chase shot it turns the shot into a path shot. |
| **Add key here**, **Add preset** | Add a new shot that starts at this moment. It goes into the list after the shot that shows at this moment (never into a pre-roll loop), and it gets the time until the next shot starts when that shot starts after the one before it, so the later shots keep their times. It goes into the file of the window only. |
| **This shot starts here** | Sets the start of the shot to the latest event seen plus the seconds since it. |
| **Add speed key here**, **Move key N here** | Adds a speed key at this moment, or moves the selected key here. |
| **Stage here** | Adds a stage action for the next sequence of the vehicle at this moment. |
| **Resume** | Gives the camera back to the shot and the sim speed back to the earlier value. |
| **Stop take**, **Save file** | End the take, or write the file. |

A pose change goes into the running take and into the file. A start time, a speed key or a new shot goes into the file only, because the timeline of a running take is fixed when it starts. The window opens by itself when a take is paused. If you close it during the pause, it stays closed until the next pause, and the edit key still resumes the take.

### Checkpoint and reset

A checkpoint is a game save that lets you fly the same take again and again from the same state. On the **Take setup** tab:

1. Stand at the start of the flight and press **Save checkpoint**. The mod saves the game as `CineCam <take name>` and stores the name in the take. A second save replaces the first.
2. Fly the take. For another run, press **Reset to checkpoint**, or the reset key (off by default). The reset ends a running take, loads the save and makes the take ready.
3. With **Start the take after a reset** on, the take starts by itself after a **Delay** (2 s by default). Without it, press **Start take**.
4. To rehearse the start of a take, turn on **Pause the run at a take time** and set **Pause at (s)**. The take or the dry run plays once up to that time and then pauses for an edit, as **Pause and edit** does. Resume plays on; a reset plays the start again. An offline capture and a replay do not pause. Turn it off for the final take.

Other mods lose their state when the game loads a save. Arm them again after a reset. A good loop: fly the take, pause where a shot needs a change, edit, resume, and reset for the next run.

On KSA build 2026.11.25.5949, the reset loads the checkpoint only when KSA can apply it in the running star system. This can include a checkpoint from another system if KSA can load it without replacing the running system. If the save needs a system switch or its system is unavailable, CineCam refuses the reset and leaves the current take and simulation speed as they are. Start the checkpoint's system before resetting the take.

### Hide the interface, sync flash

On the **Settings** page, **Hide the game interface during a take** hides the game interface while the take records. **Hide at (event)** hides it later, for example at the ignition, so you can still work with the interface until then. A pause for an edit shows it again. **White frame at the take start** draws one white frame at the start, as a mark for the cut in the video.

While CineCam hides the interface (a take, a render, or **Hide interface** in a replay), it also turns off the frame statistics of the game (the FPS and MS numbers in the corner), which the game draws even without the interface. They come back when the interface does. If you turn them on with the game key during that time, they stay on.
If the game saves settings while the statistics are hidden, it saves your FPS preference.

### Sound and picture of a take

**Take setup** has two groups for the look of the take:

- **Sound of the take**: **Music** and **Sound effects** play at a share of the volumes of the game settings: as in the game, off, 25, 50 or 75 percent. The volumes come back when the take ends.
- **Picture of the take**: **Fixed exposure** replaces the Tonemap Exposure of the game settings with the value below it (higher is brighter, the game default is 1.25). **Cloud ambient light**, **Cloud shadows** and **Reflections** can be pinned on or off, so the take looks the same on every computer. **Cloud shadows** can only be pinned on when they are on in the game settings, because the game sets their quality at its start.

The sound and picture apply while the take runs (also in a dry run, not in a shot preview), while a replay renders it, and while a replay shows it with the take camera. Your game settings come back after it, and CineCam never saves them. While the game settings window is open, CineCam shows your own values, so a pinned value cannot be saved by mistake.

**Land pictures on the apsides** is for an offline capture in orbit: a picture lands exactly on each apoapsis and periapsis that the orbit forecasts. The two pictures before it take a shorter step, so the speed of the video does not jump, and the event log gets an `exactTime` row with the picture number.

### Launch countdown

![The countdown clock over a rocket on the launch pad, three seconds before the ignition](images/countdown-clock.jpg)

**Take setup** has the group **Launch countdown**. Turn on **Countdown in this take** for a launch clock in the take, its recording, the replay and the render:

- **Length** and **Start**: the count starts at the take start, at a take time, at an event, or by the player (the countdown key, the **Start** button of the timeline, or `cinecam_countdown start`).
- **Add hold**: a built-in hold at a T-minus value for some seconds. A hold by the player (the countdown key, **Hold** in the timeline, or `cinecam_countdown hold`) waits until you resume.
- By default the countdown does not start the engines. Start them yourself, or let a flight computer launch at T-0. An ignition before T-0 ends the count and the clock goes to T+0. Without an ignition the clock waits at T-0 and ends as aborted after **Wait for the ignition**.
- **T-0 from the flight computer** ends the count at the launch time that a flight computer mod publishes, and follows it when it moves. The flight computer launches, and the count does not hold. The Quick page shows the same option while a flight computer has published a time.
- **Start the engines at T-0** presses the engine start and the staging key once, a few frames before T-0 so that the engines push at T-0, after a check that the vehicle stands on the ground, no sequence fired, no engine runs, the burn mode is manual, the vehicle has full control, the throttle is above 0 and the sim runs at 1x. An uncrewed vehicle without signal to a ground station (the game rule Require Signal) has no full control, so the countdown does not start its engines; the launch sequence says so when it starts. A failed check ends the count as aborted with the reason in the log. Do not use it together with a flight computer that launches by itself.
- **Show the clock**, **Clock position**, **Clock look** (webcast, minimal, glass or console, see [the shot file](shot-file.md#launch-countdown)) and **Clock size**: the clock is drawn over the picture, so it is in a screen recording and in the pictures of the **Screen** grab, not of the **Clean scene** grab. In a replay with the window or the timeline open, the clock is hidden; hide the interface or the timeline to see it.

The count runs on the take time and holds while the sim stands still. A speed key changes the game speed, not the pace of the count. The event log has a `countdown` row for each step, see [the event log](shot-file.md#take-folder-and-event-log).

### Launch sequence

![The launch sequence follows a rocket as it clears the tower](images/launch-sequence.jpg)

The **Launch sequence** group of the **Quick** page plays a launch of the vehicle on the pad as one take, made for the vehicle where it stands:

1. The assembly with the automatic assembly camera (**Build the vehicle first**, with its **Assembly length**).
2. A hold on the finished vehicle (**Hold on the vehicle**), while the camera keeps turning about it.
3. The launch countdown (**Launch countdown**). Its length, its clock look and **Start the engines at T-0** come from the **Launch countdown** group above. A wide shot and a crane show the vehicle on the pad.
4. A ground camera near the pad that looks up along the vehicle through the ignition and the lift-off, then a chase that ends **End after the lift-off** seconds after the lift-off (**Launch cameras**).

When a flight computer mod has published a launch time, the countdown ends at that time and the flight computer launches; CineCam then never starts the engines. If that time is too close, the assembly is shorter or left out, and a note under the buttons says so. Without a flight computer and without **Start the engines at T-0**, launch by hand at T-0: the ground camera waits for the lift-off, and the countdown waits for the ignition.

Every part can be turned off with its switch, and every part can be done by hand while the sequence runs:

- **My camera** gives you the free camera of the game while the sequence goes on: the assembly, the countdown and the launch go on, and only the camera is yours. **Sequence camera** gives the camera back to the sequence. A replay or a render of such a take plays the shots of the take, not the camera you moved. The console command `cinecam_camera free`, `take` or `toggle` does the same in any take, also when the interface is hidden. A shot preview, an offline capture and a paused take keep their camera.
- The countdown key, the **Hold**, **Resume** and **Abort** buttons and `cinecam_countdown` control the count as in any take.
- The start and stop key or **Stop sequence** ends it at any time.

The sequence does not change the shot file of the **Editor**. **Copy to editor** adds the same take to it, and the take list of the **Editor** has **New take: launch sequence** (and **New launch sequence** when the file has no take yet) for the same template. There every shot, time and part can be changed by hand, and the take records, plays in a replay and renders like any other take. **Hide the game interface** hides the interface and the window during the sequence; the keys and the console commands still work.

### Assembly of a take

![The crane lifts a stage beside the stack on the launch pad](images/assembly-crane.jpg)

**Take setup** has an **Assembly** group. **Build the vehicle piece by piece** shows the vehicle being built while it stands on the pad: the ground gear, the first stage (a long one is built lying and raised), side boosters slid in, upper stages lowered by a crane, the payload and the fairing halves last. Set **Start (take seconds)**, a **Fixed length** if the video needs one, whether to **Raise the first stage**, the **Bay side** where pieces wait, **Hide the real vehicle**, **Crane cable and hook** (a thin cable and a hook come down from above and hold a piece while the crane lifts it over or slides it in; they are part of the scene, so every picture shows them), and the **Camera**: **Shots** keeps your shots, **Auto** gives the camera to the automatic assembly camera while the assembly plays, which then rests on its last view until your next shot starts. The copy is only drawn, so the flight does not change; launch after it ends. A replay and a render of the take show the assembly too. The fields are in [the shot file reference](shot-file.md#assembly-of-a-take).

The order is automatic, and a take needs no setup for it. To change it, open **Order of the pieces** in the same group. The list shows the pieces of the vehicle on the pad, or of the recorded vehicle in a replay, in the order in which they are built, with how each one comes to its place. The copies of a symmetry set, such as two side boosters, and the halves of a fairing are one line and move together. Select a line to change it:

- **Earlier** and **Later** swap it with the line above or below. A piece cannot come before every piece that it joins, and a fairing cannot come before its payload. Such a piece stays after them, the line shows a "!", and the text under the list says why.
- **Motion**: **Auto** lets the planner choose, **Crane** lifts the piece over from the bay, **In place** builds it part by part where it stands, **Slide** builds it beside the piece it joins and slides it in.
- **Time** stretches the steps of the piece: x2 takes twice as long. A **Fixed length** still scales the whole assembly.
- **In place from the start** shows the piece at its place for the whole assembly, so it is not built.

The ground gear and the first stage are always built first and in place; **Raise the first stage** decides if the first stage lies while it is built. **Reset to automatic** removes every change. Single parts cannot be moved, only whole pieces, because a free order of parts can give a part that hangs in the air. The changes are saved in the take, and a replay and a render follow them.

## Record and capture

**Real time.** Record the screen yourself, for example with OBS. Turn on hiding of the interface for a clean picture and the white frame to mark the start in the video.

**Offline.** On the **Settings** page, under **Video**, set **Capture mode** to offline and set **Pictures per second**. The game then steps by one over this value for each picture and saves one numbered picture per frame, so the video has the exact speed at any render speed. The game may run slower than real time and makes no sound. The pictures have the size of the game window. A start from this window uses the mode, and a dry run and a preview never save pictures. The pictures are in the folder `frames` of the output folder (the folder of the take when you leave **Output folder** empty) as `000001.png`, `000002.png` and so on. The folder also holds `make-video.cmd` and `make-video.sh`. With ffmpeg on the path, run one of them, or:

```
ffmpeg -framerate 30 -start_number 1 -i frames\%06d.png -c:v libx264 -pix_fmt yuv420p -crf 16 video.mp4
```

**Game sound.** On the **Settings** page, under **Video**, turn on **Record the game sound of a take**. Each real-time take then saves the game sound as `game-sound.wav` in its take folder: the whole mix as you hear it, after your volume settings, as 32-bit float stereo at the sample rate of the game sound (about 23 MB per minute). The file starts with the take and ends with it, and it runs in real time like a screen recording, so a pause for an edit is in the file as well. The event log gives the take time of the first sample (the row `soundStart`, usually a few milliseconds after the start) and the length of the file (the row `soundEnd`), see [the take folder and event log](shot-file.md#take-folder-and-event-log). Put the file on the timeline at that take time, or at the white frame plus that time. An offline capture, a dry run and a preview record no sound, because the game mixes its sound in real time and an offline capture runs slower than real time. The game plays no sound above 10x, so the file is quiet in those parts of a take.

Add the music in the video editor. A picture that the game does not save is made again with a very small time step, and the take ends when three pictures in a row fail. A take needs free disk space for all pictures. Each run also writes an event log, see [the take folder and event log](shot-file.md#take-folder-and-event-log).

**Picture grab.** Under **Video**, **Picture grab** chooses how the offline capture and the render of a replay take each picture. **Screen** (the default) copies the finished screen image, with everything that is drawn on it, also the overlays of other mods. **Clean scene** draws the scene of the main view into its own picture, without the interface and without overlays. The game hides its interface for the frame of each picture.

**Stills.** **Take still** (on the **Settings** page under **Video**, and in the replay block) saves one picture of the current view, from a take, a replay or the free camera, at **Still size** times the window size (2 to 8, default 4). The game draws 30 frames at the larger size first, so a running flight moves on by about half a second; a replay pauses for it. The interface is hidden for that time. The stills go to `Documents\My Games\Kitten Space Agency\CineCam\stills\`. The console command `cinecam_still [scale]` does the same. The game lowers a size that does not fit into the video memory, and says so in its log.

Stills, replay previews, offline takes and replay renders share the game's screenshot capture.
Wait for the current capture to finish before starting another capture or taking a stock screenshot.
A still can take time to save after the game interface returns.

**Sound during a capture.** The pictures have no sound, so the game sound is muted during an offline capture and the render of a replay, and while a replay is open. **Game sound** on the **Settings** page turns each of these off.

## Settings and keys

Open the **Settings** page of the window. A key change is saved at once. A key that another action uses is taken from it. The keys work while the game interface is hidden. The list has only keys with no default binding in the game: `Pause`, `ScrollLock`, `Insert`, `Home`, `End`, `KpDecimal`, `KpDivide`, `KpMultiply` and `KpEnter`. A key that the game also uses, set in the file by hand, does both actions.

| Setting | Default | Action |
| --- | --- | --- |
| Open or close this window (`windowKey`) | Insert | Opens and closes the CineCam window. In a replay with the interface hidden it shows the interface again |
| Start or stop the take (`startStopKey`) | Pause | Starts the default take, or stops the running one. In a replay it closes the replay |
| Pause the take for an edit (`editKey`) | End | Pauses the running take for an edit, or resumes it |
| Reset to the checkpoint (`resetKey`) | off | Loads the checkpoint of the default take. Use a key that you do not press by chance |
| Mark a moment (`markKey`) | off | Gives a mark event in the running take or flight recording: `mark`, `mark:2` and so on |
| Play or pause a replay (`playPauseKey`) | Home | Plays and pauses an open replay. Space cannot do this, because the game moves the free camera up with it |
| Start or hold the launch countdown (`countdownKey`) | off | Starts a countdown that waits for the player, holds a running count and resumes it. Without a take it runs the countdown of the Quick page |
| `quickCountdownLength`, `quickCountdownIgnite` | 10, off | The length of the countdown of the Quick page and whether it starts the engines |
| `quickCountdownStyle` | minimal | The look of the clock of the Quick page countdown: `webcast`, `minimal`, `glass` or `console`. The Quick page has it as **Clock look** |
| Check the shot file (`reloadKey`) | ScrollLock | Developer mode only. Checks the shot file and logs the result |
| Keep this window open during a take (`showWindowDuringTake`) | off | Keeps the window on the screen while a take records |
| Record the game sound of a take (`recordTakeSound`) | off | Saves the game sound of each real-time take as `game-sound.wav` in the take folder |
| Replay of recorded flights (`experimentalReplay`) | off | Shows the replay |
| Record the flight with each take (`recordWithTake`) | off | Records the flight while a take runs, for a replay. Needs the replay |
| Mute the game during an offline capture and a render (`muteOfflineCapture`) | on | Mutes the game sound while pictures are saved |
| Mute the game during a replay (`muteReplay`) | on | Mutes the game sound while a replay is open |
| Still size (`stillScale`) | 4 | The size of a still as a multiple of the window size, 2 to 8 |
| Engine sounds in a replay (`replaySound`) | on | Plays the engine sounds of the recorded burning engines in a replay. Needs the replay |
| Developer mode (`developerMode`) | off | Shows file paths, the file section of the take, the local control and the autotest |
| `enableLocalControl` | off | Settings file only. See [Local control](development.md#local-control-from-a-terminal-developer-mode) |

The page has the groups **Video**, **Interface during a take**, **Game sound**, **Keys**, **Free camera**, **Game speed**, **Time of day**, **Experimental** and **Developer**. A label that does not fit beside its control stands on its own line above it. Other items of the page:

- **Free camera FOV**: changes the field of view of the game camera now. It goes back when the window closes.
- **Game speed now**: a slider and the buttons 0.1x to 4x. It is locked while a recording take runs, while an automatic warp runs and while a menu pauses the game.
- **Time of day**: **Move game time** moves the game time forward to the next time that the sun at the launch site has the **Sun elevation**. Turn on **Sun going down** for the evening. The game time cannot go back.
- **Interface during a take** and **Video**: see above. **Frames per second** is the frame rate of the video that the take is cut for. **Capture mode**, **Pictures per second** and **Output folder** are the capture settings. **Event names of the file** gives your own name to an event, for example `fairing` for `sequence:3`.

The settings are in `Documents\My Games\Kitten Space Agency\CineCam\settings.json`. The mod writes the file with its defaults at the first start and again when you change a setting. Use a key name of the GLFW key list, or an empty text to turn a key off. If the file cannot be read, the default keys are used, the Settings page shows the error with **Read the settings file again**, and changes are not saved until the file is correct, so your file is never replaced with the defaults.
