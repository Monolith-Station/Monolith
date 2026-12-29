sandbox-planner = SS-N-40 | Sandbox mission planner
sandbox-mode-Active = IR+ARH+IOG
sandbox-mode-SemiActive = SARH+IOG
sandbox-mode-Passive = EM/HOJ
sandbox-mode-Cursor = SACLOS
sandbox-link = Radar link
sandbox-weave = Terminal weave
sandbox-loiter = Loiter
sandbox-tubes = LAUNCHERS
sandbox-tracks = TRACK ID
sandbox-any = Any
sandbox-company-any = Any company
sandbox-company-only = Only
sandbox-company-exclude = Exclude
sandbox-flights = IN FLIGHT
sandbox-group = Group
sandbox-launch = Launch salvo
sandbox-launch-confirm = Confirm launch
sandbox-mark = Aim point
sandbox-plot = Add waypoint
sandbox-center = Center
sandbox-undo = Undo
sandbox-retask = Upload plan
sandbox-hold = Stop
sandbox-resume = Resume
sandbox-attack = Attack
sandbox-destroy = Self-destruct
sandbox-destroy-confirm = Confirm detonation
sandbox-ring = Rings: {$range}m
sandbox-position = {$x}, {$y} | {$range}m
sandbox-tube-cooldown = {$index} | {$time}s
sandbox-tube-pair = 2x {$round}
sandbox-round-Empty = EMPTY
sandbox-round-Legacy = 8K30
sandbox-round-BVK = BVK
sandbox-round-BVCM = BVCM
sandbox-round-Atlant = ATLANT
sandbox-locked = LOCK | {$name}
sandbox-track = {$name} | {$range}m
sandbox-assigned = {$count}x {$track}
sandbox-min = Min {$count}
sandbox-max = Max {$count}
sandbox-min-tooltip = Skips this track if it can't get the minimum.
sandbox-max-tooltip = Caps how many missiles this track can get from the salvo.
sandbox-flight = {$number} | {$round} | {$phase} | {$time}s
sandbox-flight-flare = {$number} {$round}  {$phase}+Flare  {$time}s
sandbox-scope-flare = {$number} FLARE
sandbox-telemetry = {$mode} {$target} | Flares left: {$decoys} | CPU: {$cost}
sandbox-processing = GUIDANCE CPU  {$used}/{$max}
sandbox-launch-load = Launch: +{$cost}
sandbox-upload-load = Upload: {$old} to {$cost}
sandbox-cost = {$cost} CPU per missile
sandbox-active-tooltip = { sandbox-cost }
    Uses its own radar and heat sensors, then follows the last known course if blinded by chaff.
sandbox-semi-active-tooltip = { sandbox-cost }
    Uses your ship's lock and follows the last known course if you lose it.
sandbox-passive-tooltip = { sandbox-cost }
    Homes in on radar without a missile warning, then goes active if the target goes quiet.
sandbox-cursor-tooltip = { sandbox-cost }
    Steer the selected flight with your cursor, no lock needed.
sandbox-tube-Empty = Load a BVK, BVCM or ATLANT to use this launcher.
sandbox-tube-Legacy = The gunnery console fires the 8K30 first in a mixed load.
sandbox-tube-BVK = Conventional warhead, tougher than a BVCM but no flares.
sandbox-tube-BVCM = Flares: +{$cost} CPU per missile
    Same warhead as the BVK, with paired flares and a hull that can go down in one hit.
sandbox-tube-Atlant = Flares: +{$cost} CPU per missile
    The nuclear warhead goes off on self-destruct too.
sandbox-link-tooltip = { sandbox-cost }
    Relays contacts beyond your ship's radar range.
sandbox-weave-tooltip = { sandbox-cost }
    Weaves around point defense on approach, then flies straight on the final run.
sandbox-loiter-tooltip = { sandbox-cost }
    Circles the last waypoint or aim point without pausing the flight timer.
sandbox-plot-tooltip = { sandbox-cost }
    Up to {$limit} waypoints, flown in order.
sandbox-undo-tooltip = Removes the last waypoint in the route, even if you moved an earlier one.
sandbox-center-tooltip = Centers on your ship and keeps the current zoom.
sandbox-position-tooltip = Cursor coordinates and distance from your ship.
sandbox-mark-tooltip = Active seekers search near this point if no track is selected.
sandbox-tracks-tooltip = { sandbox-cost }
    Spreads the salvo across as many tracks as it can, favoring the ones you picked first.
    The last track sets the aim point. Counts show the upload if no launcher is selected.
sandbox-any-tooltip = Company filters still apply.
sandbox-iff-cost = { sandbox-cost }
    Company filters only apply to identified ships.
sandbox-launch-load-tooltip = Extra CPU needed to fire all selected launchers.
sandbox-upload-load-tooltip = CPU the selected missiles use now and what they'll use after upload.
sandbox-launch-tooltip = Formation: +{$cost} CPU per missile
    Missiles share contacts and split up on approach.
sandbox-group-tooltip = Pick one missile to select its whole flight.
sandbox-retask-tooltip = Forms a new flight and starts its route over, but stopped missiles stay put.
sandbox-hold-tooltip = Pauses flight timers without freeing CPU. Missiles on the final run won't stop.
sandbox-resume-tooltip = Picks up the current plan where each missile stopped.
sandbox-attack-tooltip = Breaks loiter and sends missiles straight to the target, even if stopped.
sandbox-destroy-tooltip = Stopped missiles detonate too.
sandbox-range-tooltip = Ring spacing in meters.
sandbox-extras = Formation: +{$formation} CPU per missile. Flares: +{$decoys} CPU per BVCM or ATLANT.
    If you go over capacity, newer flights fly straight until there's enough CPU.
sandbox-no-servers = No Sandbox guidance servers online.
sandbox-insufficient = Not enough CPU for this plan.
sandbox-overload = CPU overload! Newer flights lose guidance.
sandbox-no-feed = No CPU
sandbox-phase-Cruise = Cruise
sandbox-phase-Route = Transit
sandbox-phase-Orbit = Loiter
sandbox-phase-Terminal = Terminal
sandbox-phase-Weave = Weaving
sandbox-phase-Hold = Stopped
sandbox-phase-Inertial = Inertial
sandbox-offline = No fire control link.
sandbox-no-tubes = No powered Sandbox launchers connected.
sandbox-lost = Track lost.
sandbox-no-lock = No gunnery radar lock.
sandbox-outside = Part of the route is out of range.
sandbox-launch-limits = Salvo size is outside the track limits.
sandbox-upload-limits = Flight size is outside the track limits.
sandbox-no-assignment = Can't split the missiles across these tracks.
