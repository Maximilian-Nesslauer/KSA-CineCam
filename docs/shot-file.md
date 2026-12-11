# Shot file reference

This page is the reference of the shot file format, the take folder and the event log. Back to the [README](../README.md).

The window writes this file. You never have to open it, and everything below can be set in the window. A hand-written file is useful for sharing a take or for a large edit.

The shot file is `Documents\My Games\Kitten Space Agency\CineCam\shots.json`. The mod writes an example when the file is missing. Set the environment variable `CINECAM_SHOTS` to use another file. The file is JSON with comments and trailing commas. A save keeps a `.bak` copy of the old file and refuses a file with errors. The reader names the bad field, for example `takes[0].camera[2].duration`. A field that this version does not know is kept when the file is saved. Comments are not kept.

## Frames and units

All positions are in meters and all angles in degrees. The frames of the window have these names in the file:

- The **site frame** (the World point frame) has its origin at a point on the ground (a Landmark, the anchor of the take, or the ground under the vehicle at the take start), +X up, +Y east and +Z north. The frame is fixed to the body and turns with it.
- The **vehicle frame** has its origin at the base of the vehicle, with +X toward the nose, +Y to the right and +Z down.
- The **local frame** (chase, part and vehicle-target path shots with `"frame": "local"`, shown as "horizon level") has its origin at the vehicle, or at the part for a part shot. +X points away from the center of the body, +Y east and +Z north, the same axes as the site frame, but the frame moves with the vehicle, so +X stays "up" over the whole flight. North comes from the rotation axis of the body, east is north cross up.
- The **flight frame** (`"frame": "flight"`) is the local frame turned about +X, so that +Z points along the horizontal direction of flight, +X is still away from the center of the body, and +Y is Z cross X, which makes the frame right handed. The direction of flight is the velocity over the surface (the inertial velocity minus the rotation of the body, as `Vehicle.GetSurfaceVelocityCci` gives it) without its part along up. Below 2 m/s of horizontal speed the direction holds where it was (north, when the vehicle never had a direction, for example on the pad), so a stop, a vertical ascent or a fall straight down keeps the frame steady. Above 2 m/s it turns toward the direction of the velocity, slowly near 2 m/s and at up to 180 degrees per second above 6 m/s, so a reverse turns the frame around in about one second and a velocity that crosses any direction gives no jump. In normal flight the velocity turns slower than that, and the direction is the direction of the velocity. The velocity is smoothed over about one second, so the frame does not jitter. A replay measures the velocity at the center of mass, as the game does for a live take, and after a seek it starts from the direction that the play holds there.

A shot with `"target": "site"` uses the site frame, and a shot with `"target": "vehicle"` uses the vehicle frame and moves with the vehicle. The default target is `site` for orbit, tripod and path, and `vehicle` for the others. The azimuth of an orbit or a crane is 0 at +Z (north) and 90 at +Y (east).

## Top level fields and takes

Top level fields:

| Field | Meaning |
| --- | --- |
| `formatVersion` | The version of the file format. The mod writes `2`. A file without it is version 1 and is read as before. A file with a higher version is read with a warning, and the fields that this version does not know are kept |
| `site` | Landmark id of the launch site. A take can set its own `site` |
| `fps` | Frames per second of the video. Default 60 |
| `hideUi` | Hides the game interface during a take. Default `false` |
| `hideUiAt` | An event (or alias) at which `hideUi` hides the interface, for example `"ignition"`. `"start"` or no value hides it at the take start. A take can set its own `hideUiAt` |
| `syncFlash` | Draws one white frame at the take start, as a mark for the cut. Default `false` |
| `capture` | The capture options, see below |
| `events` | Names for events, for example `"fairing": "sequence:3"` |
| `keepOut` | Boxes the camera must stay out of, see the keep-out boxes. A take can set its own `keepOut`, and then the take wins |
| `takes` | The list of takes. A file with one take can keep `camera` and `speed` at the top level |

A take has `name`, `default` (the take that starts without a name), `site`, `anchor`, `checkpoint`, `autoStart`, `autoStartDelay`, `pauseAt`, `preRoll`, `sound`, `picture`, `assembly`, `countdown`, `exactApsides`, `camera` (a list of shots, at least one), `speed` (a list of speed keys) and `actions` (a list of actions). A file with one take and no `takes` list has these fields at the top level.

`anchor` is a point on a body that is the origin of the site frame when no Landmark is named: `{ "body": "Earth", "latitude": 28.6, "longitude": -80.6, "altitude": 0 }`. Latitude and longitude are in degrees (north and east are positive, longitude 0 is the 0 meridian of the body), and `altitude` is in meters above the terrain (default 0). When a take names a `site` too, the Landmark wins and the anchor has no effect.

## Shots

Fields of every shot:

| Field | Meaning |
| --- | --- |
| `type` | `orbit`, `crane`, `tripod`, `track`, `chase`, `part` or `path`. The window calls a tripod "Fixed" and a part shot "Part mount" |
| `name` | Optional. A name that other mods (see [Integration for other mods](integration.md)) and the event log get when the shot starts: 1 to 64 letters, digits and the signs `-`, `_`, `.` and `:`. A `name` that is not such a name (an older file can have a free label there) is kept as an unknown field with a warning, and the shot has no name |
| `duration` | Length in seconds, greater than 0 |
| `target` | `site` or `vehicle`. A chase, part, path or track shot can also use `separated`, see below |
| `fov` | Vertical field of view, 1 to 150. Default 40 |
| `roll` | Turn of the camera about its view direction in degrees, -180 to 180. 0 (default) keeps the horizon level, a positive value turns the picture counterclockwise |
| `up` | Where the camera up comes from. `vehicle` keeps the up of the shot frame (for a vehicle frame the nose). `horizon` uses the direction away from the center of the body at the camera, so the horizon is level and the Earth is at the bottom. The default is `horizon` for `"frame": "local"` and `vehicle` for everything else. When the camera looks straight along the up direction, the roll stays continuous |
| `ease` | `none` (default; `inOut` for a path), `in`, `out` or `inOut` |
| `transition` | `"cut"` (default), `"blend"` (3 seconds), a number of blend seconds, or `{ "type": "blend", "seconds": 1.5 }` |
| `at` | When the shot starts, see below. The default is after the shot before |
| `avoidSun` | The smallest angle in degrees between the view direction and the direction to the sun, greater than 0 and at most 90, or `"off"` (the default). A value from 25 to 35 keeps the sun out of the picture and still lets it light the vehicle |

Fields of one shot type:

| Type | Fields |
| --- | --- |
| `orbit` | `center` (default `[0,0,0]`), `radius`, `height`, `startDeg`, `degPerSec`, `lookAt`. The camera circles the +X axis through `center` |
| `crane` | `from`, `to` (heights along +X), `radius`, `azimuth`. The camera rises and looks at the axis |
| `tripod` | `position`, `lookAt`. A fixed camera |
| `track` | `position`, `keepSize`, `fit`, `fitBy`. A fixed camera in the site frame that looks at the middle of the vehicle. With `keepSize` the field of view follows the distance, so the vehicle keeps its size on the screen |
| `chase` | `frame`, `offset`, `lookAt`, `smoothing`, `fit`, `fitBy`. Fixed to the vehicle. `frame` is `vehicle` (default), `local` or `flight`. `smoothing` is the turn smoothing in seconds (0 to 60, default 0.5). It smooths the turn of the vehicle frame, so a local shot ignores it |
| `part` | `part`, `frame`, `offset`, `lookAt`, `smoothing`, `fit`, `fitBy`. Like chase, with the origin at a part. `part` is the id or the display name of a part. An empty or unknown part uses the base of the vehicle |
| `path` | `points`, `fit`, `fitBy`, and `frame` for a vehicle-target path. A camera move through keyframes |

A chase, part, path or track shot can also have `aim`, `aimOffset` and `pick`.

A path shot has a list of `points`. Each point is `{ "t": 0.5, "position": [x, y, z], "lookAt": [x, y, z], "fov": 30, "roll": 5 }`. `t` is the share of the path from 0 to 1 at which the camera is at `position` and looks at `lookAt`. The times must rise from point to point, and the first one need not be 0. `fov` and `roll` are optional: a point without `fov` takes the `fov` of the shot, a point without `roll` has 0, and the `roll` of the shot is added to the roll of the path. The points are in the frame that `target` and `frame` name. The position and the look point run through the points on a smooth cubic curve (a centripetal Catmull-Rom spline, so the curve has no loops and no cusps), and the speed has no jump at a point. The field of view and the roll follow a monotone curve. The `ease` of the shot shapes the time over the path.

```json
{ "type": "path", "target": "site", "duration": 12, "fov": 35,
  "points": [
    { "t": 0, "position": [3, -80, -60], "lookAt": [15, 0, 0] },
    { "t": 0.6, "position": [6, -40, -25], "lookAt": [10, 0, 0] },
    { "t": 1, "position": [22, -12, -8], "lookAt": [25, 0, 0], "fov": 22 }
  ] }
```

In a blend, the weight follows a smootherstep curve, so the camera starts and stops gently. The point that the camera looks at is mixed with the same weight, so a subject that both shots look at stays in the picture. When the two shots are tied to different frames (for example a site tripod and a vehicle chase), the camera position follows a curve that swings around the subject instead of the straight line. A blend between two shots of the same frame stays a straight line. A cut is not changed.

`fit` is a number, the share of the picture height that the whole vehicle should fill, for example `0.7`, or `"off"` (the default). The field of view is set in every frame from the distance to the middle of the vehicle and from the size of the vehicle, so the vehicle keeps its share while it flies away. The field of view stays between 5 and 90 degrees. `fit` replaces the `fov` of the shot and of its path points, and `keepSize`. A part shot frames the whole vehicle, not the part. `"fitBy": "size"` (the default) fits the diagonal of the length and the width of the vehicle, so the field of view does not change when the vehicle turns. `"fitBy": "height"` fits only the length along the nose axis of the vehicle (+X), the height of a rocket on the pad, so a slim rocket fills its share of the picture height and a wide one can stand out at the sides. In the window this is the field **Fit by** below **Share of the picture height**.

```json
{ "type": "chase", "frame": "flight", "offset": [15, 8, 120], "lookAt": [10, 0, 0], "fit": 0.7, "duration": 12, "transition": 2 }
```

`"aim": "vehicle"` (the default is `"look"`) makes the camera look at the center of the bounding box of the vehicle in every frame, and `lookAt` or the look points of a path are not used. The mod measures the extent again when the part count changes, so the aim follows the vehicle after a stage separation. `aimOffset` is an optional `[x, y, z]` that moves the look point away from the center, in the frame of the shot.

`"avoidSun": 30` keeps the angle between the view direction and the direction to the sun at 30 degrees or more. When the shot looks closer to the sun, the camera moves on a circle around its look point until the angle is reached. The look point and the distance to it stay. The move eases over about one second. The check is skipped while the body hides the sun from the camera. A preview in the window does not use `avoidSun`.

`"target": "separated"` makes the shot follow the vehicle that most recently split off from the controlled vehicle, with `fit`, `aim` and the offsets applied to that vehicle. A vehicle counts when it was not in the star system at the take start, orbits the same body as the controlled vehicle, and was within 200 m of it when it first showed up. A decoupler makes such a vehicle, and so does an undocking. `"pick": "newest"` (the default) takes the one that appeared last, and `"pick": "nearest"` the one that is nearest to the controlled vehicle now. A vehicle that was destroyed is dropped. While no vehicle has separated, the shot follows the controlled vehicle. In the window this is the **Follows** and **Pick** fields.

```json
{ "type": "chase", "target": "separated", "pick": "newest", "frame": "local", "offset": [0, 30, -20], "aim": "vehicle", "fit": 0.5, "avoidSun": 30, "duration": 8, "transition": 1 }
```

## Rehearsal pause

`"pauseAt": 12` is a field of a take: a take or a dry run plays once up to this take time in seconds (above 0 and at most 86400) and then pauses for an edit, as the edit key does. Resume plays on, and the run does not pause there again. Use it to rehearse the start of a take: with **Start the take after a reset** on, each reset plays the start and stops at the same moment. An offline capture, a shot preview and a replay do not pause, and the event log of a run has a row `info, pauseAt` that says the time. In the window this is the switch **Pause the run at a take time** with the field **Pause at (s)** on the **Take setup** tab. Turn it off for the final take.

The pause time does not fit into `preRoll`, which loops or plays the opening shots until a flight event and then goes on without a stop: the pause stops the sim and gives the camera free, which only the edit pause of a live run can do.

## Pre-roll and triggers

`"preRoll": { "until": "liftoff", "loop": true }` is a field of a take. The shots before the first shot that starts on that event are the pre-roll block. They repeat as a loop, each shot after the one before with its own `transition`, until the event comes. Then the shot that is active is left through the transition of the waiting shot. The first shot may start at a time. The other shots of the block must follow the one before. Without `preRoll`, or with `"loop": false`, the shots play once, and a shot that waits holds the last pose of the shot before. In the window this is the switch **Repeat the opening shots until an event** above the shot list, with the field **Until the event** and the switch **Loop the opening shots** (off plays them once and holds the last pose).

A trigger (`at` of a shot, a speed key or an action) is a take time in seconds (`"at": 12.5`), an object with a time (`{ "time": 12.5 }`), or an event with a delay (`{ "event": "liftoff", "delay": 3 }`). A negative delay works only for altitude, speed, ground, slow, q and maxq events. For other events it is set to 0 with a warning. A blend needs seconds above 0, and it lasts 3 seconds when the file gives no length.

## Speed keys

A speed key:

| Field | Meaning |
| --- | --- |
| `at` | When the key starts |
| `to` | The sim speed to reach, 0 to 1000 |
| `ramp` | Seconds to reach it from the speed at the start of the key. Default 0 |
| `ease` | Default `inOut` |

The speed track starts to write the speed when its first key starts. Before that the take leaves the sim speed alone, except that a take started while the sim is stopped (speed 0) sets it to 1x. Speeds above 30 lock the manual throttle in the game. The take does not write the speed while an automatic warp runs or a menu pauses the game, and it gives the earlier speed back at the end.

## Actions

Actions. An action is `stage` or `cue`.

| Field | Meaning |
| --- | --- |
| `at` | When the action fires. It is required. A negative delay works for altitude, speed, ground, slow, q and maxq events only |
| `action` | `stage` or `cue` |
| `sequence` | Optional, for a stage action only. The number of the sequence that must be the next one when the action fires |
| `name` | Required for a cue: 1 to 64 letters, digits and the signs `-`, `_`, `.` and `:`. A stage action keeps a `name` field as an unknown field |

```json
"actions": [
  { "at": { "event": "altitude:90000" }, "action": "stage", "sequence": 3 },
  { "at": { "event": "liftoff" }, "action": "cue", "name": "overlay-in" }
]
```

A `cue` changes nothing in the flight. It gives its name to other mods at its time, see [Integration for other mods](integration.md), and writes a row of the kind `cue` into the event log. It fires once per run in a live take, a dry run, a replay and a render. A stage action that waits for its sequence does not hold a cue back. A cue whose trigger was not reached when the take ended gets a `warning` row, as a stage action does. An older version of CineCam does not read a file with a cue.

The rest of this section is about the stage action.

A `stage` action sends the staging key of the game for the controlled vehicle. The key fires the next sequence that was not fired yet, in order, and it cannot pick a number. With `sequence` set, the action fires only when that sequence is the next one. If an earlier sequence has not fired yet, the action waits up to 10 seconds of take time for it and then is skipped. If a later sequence is next, or none is left, or the vehicle has no full control (an uncrewed vehicle without signal), the action is skipped at once. The log says why. An action that waits holds back the actions after it.

- The key goes through the input queue of the vehicle (`InputEvents.VehicleInputBuffer` with `InputAction.CameraUp` on key release), the same path as a key press, so another mod that patches `SequenceList.ActivateNextSequence` handles it as staging by the player.
- The action checks `SequenceList.GetNextSequenceNumber()` first. It sends at most one key until the active sequence has changed, and a key that does not take effect for 2 seconds counts as lost.
- Each action fires once per run. A dry run never fires it, and a preview has no actions.
- An action that was not reached, or not fired, when the take ended gets a `warning` row in the event log. Make the last shot long enough to reach it.

A sequence whose parts all leave the vehicle when it fires, for example a fairing, is removed by the game inside the same call. The mod therefore watches every call of `SequenceList.ActivateNextSequence` and reports the sequence that was next before the call. The watch only reads.

## Sound and picture of a take

`sound` sets the game sound while the take runs, as a share of the volumes of the game settings from 0 (off) to 1 (as set). A missing field keeps the volume.

| Field | Meaning |
| --- | --- |
| `music` | The music of the game |
| `effects` | The sound effects: engines, wind, alerts and the other sounds of the world |

`picture` replaces graphics settings of the player while the take runs, while a replay renders it and while a replay shows it with the take camera. A missing field keeps the setting of the player. The settings of the player come back after it, and CineCam never writes the settings file of the game.

| Field | Meaning |
| --- | --- |
| `exposure` | The exposure of the tonemapper (Tonemap Exposure in the game settings), 0.01 to 100. The game default is 1.25 |
| `cloudAmbientLight` | `true` or `false`: the light of the clouds on the vehicle and the ground |
| `cloudShadows` | `true` or `false`: the shadows of the clouds. `true` works only when they are on in the game settings, because the game sets their quality at its start |
| `reflections` | `true` or `false`: the reflections and the ambient light on the vehicle (Vessel Ambient Lighting in the debug menu of the game) |

```json
"sound": { "music": 0, "effects": 0.5 },
"picture": { "exposure": 1.8, "cloudShadows": false }
```

`"exactApsides": true` makes an offline capture land a picture exactly on each apoapsis and periapsis that the orbit of the vehicle forecasts, in the same free flight as the `apoapsis` and `periapsis` events: no ground contact, outside the atmosphere, a closed orbit, and on a body without an atmosphere a periapsis above the terrain. When an apsis is less than two pictures ahead, the two pictures before it share the way, so no picture steps less than half of the normal step, and the game time after the apsis is a little behind the speed track (less than one picture step). The log gets an `info` row `exactTime` that names the picture and the game time. A realtime take ignores the field.

## Launch countdown

`countdown` gives a take a launch clock: it counts from T-minus the length to T-0, can hold, and after the ignition shows the time since the ignition (T+). The clock has the look of the game consoles: the digits in the gauge font, a status line (`GO`, `HOLD`, `WAITING FOR IGNITION`, `IGNITION`, `LIFTOFF`, `ABORT`), a progress bar and, after an abort, its reason.

| Field | Meaning |
| --- | --- |
| `length` | Seconds of the count, 1 to 3600. Default 10 |
| `at` | When the count starts: a take time in seconds, an object with `event` and `delay` as for a shot, or `"manual"` for the countdown key, the console command or the button. Default the take start. A negative delay is set to 0 |
| `ignite` | `true` makes CineCam start the engines at T-0, see below. Default `false` |
| `sequence` | With `ignite`: the sequence that must be the next one at T-0 |
| `t0` | `"take"` (default) counts the length on the take time. `"launchProvider"` ends the count at the launch time that a flight computer mod publishes, see below |
| `igniteLead` | With `ignite`: the frames, 0 to 10, by which the engine start comes before T-0. Default the frames that CineCam measured on this vehicle, see below |
| `holds` | Built-in holds: a list of `{ "at": -10, "seconds": 8 }`. `at` is a countdown value from minus the length up to but not including 0 |
| `showAfter` | Seconds that the clock shows after the ignition. Default 10 |
| `waitTimeout` | Seconds at T-0 without an ignition, after which the count ends as aborted. Default 20 |
| `overlay` | `show` (default `true`), `position` (`bottom`, `top`, `bottom-left`, `bottom-right`), `style` (see below) and `scale` (0.25 to 4) |

```json
"countdown": {
  "length": 30,
  "at": { "event": "mark" },
  "holds": [ { "at": -10, "seconds": 8 } ],
  "overlay": { "position": "bottom-left" }
}
```

The `style` of the overlay sets the look of the clock: `webcast` has no box, only a soft dark band along the edge of the picture, a small `T-` and large digits; `minimal` (the default) is the digits and a status dot with a soft shadow; `glass` puts the clock on a small translucent panel with a thin border; `console` is a small translucent copy of the bezel of the game consoles with the digits in the gauge font. The `glass` and `console` panels always keep one line for the reason of an abort, so they do not change their size when it comes; `webcast` and `minimal` have no box and take room for it only while it shows. Every style shows the status, the progress, the reason of an abort and the fades.

The count runs on the take time, the time of the video. It stops with a pause for an edit, and it holds while the sim stands still. At a sim speed other than 1x it still counts in take time, so a speed key changes the game speed and not the pace of the count. The player can hold, resume and abort the count with the countdown key, the console command `cinecam_countdown start|hold|resume|abort` and the buttons of the timeline.

By default the countdown does not start the engines. It follows the launch that the player or a flight computer starts: an ignition before T-0 ends the count at once (the step `early`) and the clock goes to T+0. At T-0 without an ignition the clock shows `WAITING FOR IGNITION`, and after `waitTimeout` it ends as aborted with the reason `no ignition`. A flight computer can read the time of T-0 from the integration API.

With `"ignite": true`, CineCam presses the engine start and then the staging key, once per countdown and never again in the take. The game applies the keys in the next frame and lights the engines some frames later, so CineCam sends the keys that many frames before T-0 and the first thrust lands on T-0. The count still shows T-0 at T-0, the row `t0` stays at T-0, and the row `ignite` has the time and the countdown value of the send. A thrust that comes a frame before T-0 counts as the ignition at T-0, not as an early one. After the send the count cannot hold any more, but it can still abort. The frames from the keys to the first thrust depend on the vehicle: the stock Rocket needs 2, a vehicle with a longer propellant feed can need more. CineCam measures them at each launch and writes the row `info ignitionLead` with `frames=<measured>; lead=<sent>`; the next countdown of a vehicle with the same name in this game uses the measured frames. The first countdown of a vehicle uses 2, and `igniteLead` sets a fixed number (0 sends in the frame of T-0). CineCam sends the keys only when, in that frame, the vehicle stands on the ground, no sequence has fired, no engine runs, the burn mode is manual, the vehicle has full control (an uncrewed vehicle without signal has not, and the reason says "no signal" with the cause), the sim runs at 1x, the throttle is above 0 and the staging key of an action is not still in the queue. A failed check ends the count as aborted with the reason in the log. Without an ignition 5 seconds after the keys, the count ends as aborted too. A dry run never starts the engines. Do not use `ignite` together with a flight computer that launches by itself. A warning at T-10 says when the throttle is 0, the burn mode is not manual or the vehicle has no full control.

With `"t0": "launchProvider"`, a flight computer mod sets T-0 (see [the integration page](integration.md#a-flight-computer-sets-t-0)). The count starts at its trigger at the value of the published launch time, and it follows the time when the flight computer moves it (the step `retime`). The flight computer launches, so `ignite` and the holds of the take do not apply (the reader warns), and the countdown key and the buttons do not hold the count; an abort still works. A flight computer that takes its time back less than 0.5 s before it, or after it, has launched, and the count waits at T-0 for the ignition. Without a published time the clock shows `WAITING FOR THE FLIGHT COMPUTER` (the step `standby`) and ends as aborted after `waitTimeout` with the reason `no launch time from the flight computer`. An ignition before T-0 ends the count with `early`, as in a count of the take.

In a replay and its render, the clock follows the countdown that the flight recording kept. A recording without one puts T-0 exactly on the recorded ignition, and a recording without an ignition starts the count at its trigger. An older version of CineCam keeps the `countdown` field of a take as an unknown field and writes it back.

## Assembly of a take

`assembly` builds the vehicle piece by piece while it stands on the pad, as in an assembly building: the ground gear first, then the first stage (a long one is built lying on the ground and raised), side boosters slid in, upper stages lifted by a crane and lowered, the payload, and the fairing halves last. The pieces come from the part tree and the enabled decouplers of the vehicle, and each piece is built from the bottom up along its connections. CineCam draws a copy of the vehicle for it; the real vehicle stays where it is, nothing of the flight changes, and the real vehicle shows again at the end. The take defines the assembly, so a recording of the take needs no extra data: a replay and a render build the copy from the recorded vehicle of the segment that the take follows.

| Field | Meaning |
| --- | --- |
| `at` | When it starts, a trigger as for a shot: a take time, or an event with a delay. Default: the take start. A negative delay is set to 0 |
| `targetDuration` | The length in seconds, 5 to 3600. Every move is scaled to fit. Without it the length follows the size of the vehicle |
| `erect` | `auto` (default) builds a first stage that is at least three times as long as it is wide lying on the ground and raises it. `on` always does it, `off` builds it standing |
| `bay` | `+y`, `-y`, `+z` or `-z` in the axes of the vehicle: the side where pieces wait and the first stage lies. `auto` or no value takes the side away from the ground gear and the side boosters |
| `hideVehicle` | `true` (default) hides the real vehicle while the copy plays. `false` keeps it in the picture |
| `crane` | `true` (default) draws a thin cable and a hook that come down from above the vehicle and hold a piece while it is lifted over from the bay or slid in from the side, and go up after it. `false` leaves them out. They are part of the scene, so they show in every picture of a render |
| `camera` | `shots` (default) keeps the shots of the take. `auto` gives the camera to the automatic assembly camera while the assembly plays: it opens close on the first parts, frames the place where each part lands with the parts around it, keeps a piece that moves, the place where it lands and, for a crane lift or a slide, the whole stack in the picture, and turns slowly from the side where the pieces wait to a three-quarter view of the whole vehicle. It rests on that view until the next shot starts, so the end is no cut. The camera is the same in a replay and a render |
| `pieces` | Optional changes to single pieces, see below. Without it the planner decides everything |

```json
"assembly": { "at": 2, "targetDuration": 40, "camera": "auto" }
```

### Changes to single pieces

The planner gives the order and the motion of every piece. `pieces` changes them for single pieces, and the planner applies each change within its rules. The editor writes this list (see [the guide](guide.md#assembly-of-a-take)); each entry names one piece by its `key`.

| Field | Meaning |
| --- | --- |
| `key` | The piece: the key of its lowest part and the template id of that part, such as `"2:CoreServiceModuleA_Prefab_SetA2DoubleA"`. Part keys count the parts depth first from the root part of the vehicle, so the key stays the same for one vehicle across game starts and in a replay of its recording. The key of any copy of a symmetry set names the whole set |
| `order` | The wanted place in the order list, 0 first. The other pieces keep their order around it. A piece never comes before every piece that it joins, and a fairing never before the payload that it closes around: such a piece waits until they are placed, and the plan warns about it. The ground gear and the first stage keep their places at the start |
| `motion` | `auto` (default) chooses by the kind of the piece. `crane` builds it in the bay, lifts it above everything placed and lowers it. `inPlace` builds it part by part at its final place. `slide` builds it on the ground beside the piece that it joins, raises it to its height and slides it in from the side. The first stage and the ground gear are always built in place, and `erect` decides if the first stage is raised |
| `skip` | `true` shows the piece at its place from the start and does not build it. Other pieces can join it. CineCam shows it from the start, and does not hide it until the end, because a whole piece that appears in one frame at the end draws the eye, and the pieces that join it would hang in the air |
| `pace` | A factor from 0.25 to 4 on the time of every step of the piece: `2` takes twice as long. `targetDuration` still scales the whole plan |

```json
"assembly": {
  "camera": "auto",
  "pieces": [
    { "key": "2:CoreServiceModuleA_Prefab_SetA2DoubleA", "order": 1, "motion": "slide" },
    { "key": "0:CoreCommandA_Prefab_MediumCapsuleVariantA", "pace": 1.5 }
  ]
}
```

A key that names no piece of the vehicle, for example after the vehicle changed, is ignored, and the plan says once how many were ignored. An older version of CineCam keeps the field and gives it no effect. The writer leaves out an entry that changes nothing, and leaves out `pieces` when no entry is left.

The assembly plays once per run. A dry run shows it, a shot preview does not, and a pause for an edit holds it. The copy is drawn by the frame of the vehicle in each frame, so a vehicle that moves takes the copy with it. Crew in their seats, the plumes and the parachutes of the vehicle do not show in the copy. The event log gets the rows of the kind `assembly`: `start` (with the part, piece and step counts and the length), one `piece` row for each move of whole pieces and for the raise of the first stage, and `end`. The console command `cinecam_assembly export [vehicle id]` writes the files of the assembly of the controlled or the named vehicle, see the integration notes.

## Capture options

The capture options:

| Field | Meaning |
| --- | --- |
| `mode` | `realtime` (default) or `offline` |
| `fps` | Pictures per second of the offline mode. Default is the `fps` of the file |
| `folder` | Output folder of the offline mode. A relative path is relative to the folder of the take |
| `scale` | Only 1 works. The pictures have the size of the game window. A supersampled still is made with **Take still** or `cinecam_still` |
| `grab` | `swapchain` (default) copies the finished screen image with all that is drawn on it, also the overlays of other mods. `clean` draws the scene of the main view into its own picture without the interface and the overlays. Both work for the offline capture and the render of a replay |

## Keep-out boxes

Keep-out boxes. `keepOut` is a list of boxes in the site frame, for a pad, a trench or a tower. The window has no editor for them.

```json
"keepOut": [
  { "min": [-12, -40, -40], "max": [0, 40, 40], "name": "deck" },
  { "min": [0, -6, -6], "max": [90, 6, 6], "name": "tower" }
]
```

`min` is the corner with the lowest up, east and north values, `max` the opposite corner, and `name` is optional. Whenever the final camera position of a take is inside a box, the camera moves to the nearest face of the box that is not the bottom face, plus a margin of 1 m, and the point that it looks at stays. A preview, a paused take and the free camera do not use the boxes. The boxes act for a camera within 5 km of the site origin. A take can set its own `keepOut`, which replaces the list of the file for that take, and an empty list turns the boxes off for the take.

## Events

Events, as the file names them:

| Event | When it happens |
| --- | --- |
| `ignition` | A core of an engine of the vehicle has a throttle above 0. Thrusters do not count. This is the first ignition (`ignition:1` is the same event) |
| `ignition:N` | The Nth ignition of the take. A new ignition is the engines coming on after all were off, or an engine that was not running before and that lights at least 5 seconds after the last ignition while others still burn. Engines of one stage that light a moment apart count as one ignition |
| `liftoff` | The vehicle has no ground contact any more |
| `burnout`, `burnout:N` | All engines turn off after they ran for at least one second. The Nth time |
| `sequence:N` | Sequence N of the vehicle fired: its number became the active one, or a call of the staging method fired it and the game removed it at once because its parts left the vehicle (each number that was skipped is reported too) |
| `altitude:M` | The altitude above the mean radius of the body is M meters or more. It is for a climb: a take that starts above M sees it at the start. The delay may be negative |
| `speed:V` | The speed over the surface is V meters per second or more. It is for an acceleration: a take that starts faster sees it at the start. The delay may be negative |
| `ground:M` | The lowest corner of the part bounding box comes down to M meters or less over the terrain or the sea under the vehicle, for example `ground:100` before a landing. M is 0 or more. The take must first see the vehicle without ground contact and more than M plus 1 m (plus 2 percent of M above 50 m) over the ground, so a vehicle on the pad or landed does not give the event while it stands; it comes on the descent after the vehicle flew above that height. The height is measured from the center of mass straight down to the terrain or the sea level under it, less the depth of the lowest corner of the part bounding box below the center of mass. A pad or a building does not count as ground, and on a slope the value at rest is not exactly 0, so use `landed` for the touchdown. The delay may be negative |
| `slow:V` | The speed over the surface falls to V meters per second or less, for example `slow:50` on the last part of a landing. V is more than 0. The take must first see the vehicle without ground contact and faster than V plus 0.5 m/s, so a vehicle at rest or driving on the ground does not give the event. It is the first time the speed falls to V, which can also be the top of a vertical hop. The delay may be negative |
| `landed`, `landed:N` | The vehicle has ground contact again after the lift-off, after at least one second without it (so a bounce does not count) |
| `soi`, `soi:N` | The vehicle changed the body whose sphere of influence it is in. The log names both bodies |
| `apoapsis`, `apoapsis:N` | The vehicle passed the highest point of its orbit: the speed away from the body center changed from outward to inward. Only in free flight: no engine runs, the orbit is closed, and the vehicle is above the atmosphere. On a body without an atmosphere the periapsis must also be above the highest terrain. So the coast after an ascent has its apoapsis, while a burn and the top of a hop on an airless body give none |
| `periapsis`, `periapsis:N` | The vehicle passed the lowest point of its orbit, with the same rules as the apoapsis |
| `docked`, `docked:N` | A docking port of the vehicle was connected. When the game makes a new vehicle at the docking and gives it the control, the take follows it |
| `undocked`, `undocked:N` | A docking port of the vehicle lost its connection, not within one second of a fired sequence. The take follows the vehicle that the game gives the control to |
| `mark`, `mark:N` | The player gave a mark with the mark key or `cinecam_mark` during the take, or during the flight recording that a replay plays |
| `q:P` | The dynamic pressure on the vehicle is P pascals or more, for example `q:20000` for 20 kPa. It is for a climb through the air: a take that starts at a higher pressure sees it at the start. The pressure is half the air density at the altitude times the square of the speed over the surface, as the game computes it. The delay may be negative |
| `maxq`, `maxq:N` | The peak of the dynamic pressure (max Q), for example in the ascent and again in a reentry. The event has the time of the peak, but a live take knows the peak only when the pressure has fallen 3 percent (at least 100 Pa) below it, which takes a few seconds. So a shot at `maxq` starts in a live take when the event comes, and a shot with a later delay starts at its time after the peak. Use a negative delay to start before the peak: the take predicts it from the change of the pressure. A peak below 1 kPa, a peak with ground contact and a take that starts after the peak give no event. The next max Q needs the pressure below half of the last peak first. A replay knows the peak at once and starts the shot there |
| `gimbal-limit`, `gimbal-limit:N` | An engine gimbal of the vehicle reaches 98 percent of its deflection limit while an engine runs, for example in a hard turn. It comes again after every gimbal was below 90 percent |
| `explosion`, `explosion:N` | A part of the vehicle, or the whole vehicle, blew up (a part failure or a crash). The log says which part and why. When the explosion destroys the whole vehicle and no vehicle with its parts gets the control, the take ends, and the event is the last row of its log |
| `control-lost`, `control-lost:N` | The vehicle lost its control: no able crew, or a probe core that is unpowered, switched off, failed, in storm standby or rebooting, or an uncrewed vehicle without signal when the game rules leave it no control (the reason is then "no signal" and the signal status, for example "no signal, occluded"). A loss of signal that leaves attitude control is no loss of control. The log names the reason. A vehicle without a control module gives no event |
| `control-back`, `control-back:N` | The vehicle has control again |
| `reboot`, `reboot:N` | A probe core reboots after a radiation upset (the radiation rule of the game) |
| `probe-failed`, `probe-failed:N` | One more probe core of the vehicle has failed from radiation |
| `power-low`, `power-low:N` | A probe core shows the status light for low power (less than 5 minutes of power left) or is out of power. A warning that comes again within 10 seconds after it cleared is the same warning |
| `life-support-low`, `life-support-low:N` | The life support forecast of the crew falls to low (less than a day), critical (less than an hour) or out. Only with the life support rule of the game. A warning that comes again within 10 seconds after it cleared is the same warning |
| `incapacitated`, `incapacitated:N` | One more kitten on board cannot act any more. Only with the life support rule |
| `arrival`, `arrival:N` | The mission of the vehicle reached its destination body: the vehicle entered its sphere of influence. The log names the body |
| `eva`, `eva:N` | A kitten left the vehicle on EVA. The take stays on the vehicle while the kitten is out, although the game gives the control to the kitten |
| `board`, `board:N` | A kitten boarded the vehicle |

Each event is reported once per take. A take that starts in flight sees the past events at the start, but not a `ground` or `slow` event, which needs the value above the target in the take first. The events of the flight state (`control-lost` to `incapacitated`, `arrival` and `gimbal-limit`) come only from a change during the take, not from the state at its start. An event name is not case sensitive.

An alias in `events` must not have the name of an event that the reader knows, except the events that came with CineCam 0.4.0 (`q` and the events from `maxq` on in the table): an older file can have an alias such as `"maxq": "altitude:11000"`, and the alias keeps its meaning.

A shot that cuts 2 seconds before the vehicle comes down to 100 m over the ground:

```json
{ "type": "chase", "target": "vehicle", "offset": [-30, 10, -15], "lookAt": [0, 0, 0], "duration": 20, "at": { "event": "ground:100", "delay": -2 } }
```

## Take folder and event log

Each take run writes a folder `Documents\My Games\Kitten Space Agency\CineCam\takes\<date>-<time>-<take name>\`. It holds a copy of the shot file and the log `events.csv` with the time of every event, shot, speed key, action and cue. With **Record the game sound of a take** on, a real-time take also writes `game-sound.wav`, the game sound of the take in 32-bit float stereo.

The sound file has three rows of the kind `info` in the log (`warning` when something failed):

| Name | Detail |
| --- | --- |
| `sound` | `recording` with the file, the sample rate and the format, or why the take records no sound (an offline capture) |
| `soundStart` | `firstSampleTakeSeconds`: the take time of the first sample of the file. Put the start of the file at this take time |
| `soundEnd` | `seconds`: the length of the file; `droppedSeconds`: sound that the disk could not take in time, which the file holds as silence at its place so the timing stays |

The file runs in real time, also through a pause for an edit, as a screen recording does. So the same pause shift of the marker tool below fits the file: its sample at real time `t` after the first sample is at take time `firstSampleTakeSeconds + t` minus the pauses before it.

The row of a shot with a name has `name=<name>` in its detail.

A take with a countdown writes rows of the kind `countdown`. A step of the count has its name (`start`, `hold`, `resume`, `abort`, `t0`, `ignite`, `early`, `ignition`, `liftoff`, `standby`, `retime`) and `value=<countdown seconds>` in its detail, plus the reason of a hold or an abort. A count with T-0 from the launch provider writes a row `provider` for each new launch time, with `source=<mod>; gameSeconds=<launch time>; inSeconds=<seconds to it>`, or `cleared`. The `realSeconds` of a step is its exact take time, which can be a little before the frame that found it.

`scripts/events-to-markers.py` turns the event log into markers for a video editor, so the cuts can follow the flight. It needs Python 3 and nothing else.

```
python -I scripts/events-to-markers.py events events.csv --fps 60 --flash-seconds 2.5
```

It writes `markers.edl` and `markers.csv`. The CSV has the columns `timecode`, `frame`, `videoSeconds`, `kind`, `name`, `detail` and `color`. In DaVinci Resolve, use **Timeline > Import > Timeline Markers from EDL** and choose the file. The import has not been run in Resolve yet, so check the first import against the CSV.

| Option | Meaning |
| --- | --- |
| `--fps` | Frame rate of the timeline. Default 60. |
| `--start-tc` | Start timecode of the timeline. Default `01:00:00:00`. |
| `--flash-seconds`, `--flash-frames` | Where the white frame is in the video. Default 0. The video clip must start at the start of the timeline. |
| `--kinds` | The kinds of rows to include, comma separated, or `all`. Default `event,shot,speed,action,cue,countdown,assembly`. A row of the kind `assembly` that moves a piece is named after the label of its step. |
| `--no-pause-shift` | Do not add the length of earlier pauses to the later rows. |
| `-o` | Output path without extension. |

Without a white frame row in the log, the take start is the zero. A take clock stops during a pause for an edit while the screen recording goes on, so the tool adds the length of earlier pauses to the later rows.

The columns of `events.csv`:

| Column | Meaning |
| --- | --- |
| `realSeconds` | Take time. In an offline capture it is the picture number over the picture rate |
| `gameSeconds` | Game time since the start of the universe |
| `missionSeconds` | Seconds since the ignition, or 0 before it |
| `simSpeed` | The sim speed |
| `frame` | The picture number of an offline capture, empty in real time |
| `kind` | `take`, `event`, `shot`, `speed`, `action`, `cue`, `countdown`, `assembly`, `pause`, `marker`, `info` or `warning` |
| `name` | The event, shot or key, or the name of a cue |
| `detail` | More text |

## Example

A complete example:

```json
{
  "fps": 60,
  "hideUi": true,
  "events": { "stageSeparation": "sequence:2" },
  "capture": { "mode": "offline", "fps": 30 },
  "takes": [
    {
      "name": "launch",
      "default": true,
      "camera": [
        { "type": "orbit", "target": "site", "radius": 120, "height": 25, "degPerSec": 6, "lookAt": [30, 0, 0], "duration": 12, "fov": 40 },
        { "type": "tripod", "target": "site", "position": [3, -60, -45], "lookAt": [15, 0, 0], "duration": 8, "fov": 30, "at": { "event": "ignition" } },
        { "type": "chase", "target": "vehicle", "offset": [-25, 8, -12], "lookAt": [10, 0, 0], "smoothing": 0.8, "duration": 20, "fov": 45, "transition": { "type": "blend", "seconds": 1.5 }, "at": { "event": "liftoff", "delay": 4 } },
        { "type": "chase", "target": "vehicle", "offset": [-40, 15, -20], "lookAt": [10, 0, 0], "duration": 40, "fov": 40, "transition": 2.5, "at": { "event": "altitude:5000", "delay": -2 } }
      ],
      "speed": [
        { "at": { "event": "ignition" }, "to": 0.25, "ramp": 0.5 },
        { "at": { "event": "liftoff", "delay": 6 }, "to": 1, "ramp": 2 },
        { "at": { "event": "stageSeparation" }, "to": 0.25, "ramp": 1 }
      ]
    }
  ]
}
```
