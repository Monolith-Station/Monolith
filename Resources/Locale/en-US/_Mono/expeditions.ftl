expedition-district-title = Freight district (shared)
expedition-district-industrial = Industrial works (shared)
expedition-district-evacuation = Evacuation zone (shared)
expedition-district-cordon = Medical cordon (shared)
expedition-district-orders = Shared contracts
expedition-district-no-orders = No open contracts
expedition-district-job = [bold]{$location}    ${$reward}[/bold]
    {$task}
expedition-contract-hidden =
    { $count ->
        [one] [color=gray]1 hidden modifier[/color]
       *[other] [color=gray]{$count} hidden modifiers[/color]
    }
expedition-contract-signal = Cargo beacon detected in sector {$sector}.
expedition-contract-north = North lab
expedition-contract-south = South surplus store
expedition-contract-warehouse = Warehouse receiving
expedition-contract-collect = Collect ${$reward}
expedition-contract-pending = On return: ${$reward}
expedition-contract-earned = Collect ${$reward} at your ship's expedition console after extraction.
expedition-district-idle = No expedition available.
expedition-medical-location = the expedition site
expedition-district-lab = Bring back the blue records folder.
expedition-district-surplus = Bring back the red sales ledger.
expedition-district-freight = Bring back the yellow manifest.
expedition-district-relay = Hold the uplink until the upload finishes.
expedition-district-override = Start the decoder. Use it again when it lights up.
expedition-district-jammer = Smash the jammer in the back.
expedition-district-safe = Grab the cash from the payroll case.
expedition-district-disarm = Defuse the bomb behind the racks.
expedition-district-charge-arrived = Defuse the bomb at warehouse receiving!
expedition-folder-value = After extraction, use this on a powered expedition console for ${$reward}.
expedition-relay-hold = Stay within {$range}m of the uplink. {$seconds}s left.
expedition-relay-progress = Upload: {$seconds}s left.
expedition-relay-lost = Upload interrupted!
expedition-relay-stolen = Someone took over your upload!
expedition-safe-alarm = Payroll alarm at the surplus store! Case unlocks in {$seconds}s.
expedition-safe-wait = Unlocks in {$seconds}s.
expedition-safe-unlocked = Unlocked.
expedition-safe-ready = Payroll case unlocked.
expedition-override-ready = Click the decoder now!
expedition-override-start = The screen lights up in {$delay}s and stays lit for {$window}s.
expedition-override-wait = Screen lights up in {$seconds}s.
expedition-override-now = Screen goes dark in {$seconds}s.
expedition-override-early = Too soon, the decoder reset!
expedition-jammer-smash = You'll have to smash it!
expedition-district-freight-arrived = Grab the yellow manifest at warehouse receiving.
expedition-district-extract-first = Extract first!
expedition-district-paid = Paid ${$reward}.
expedition-district-dropped = Hands full! ${$reward} at your feet.
expedition-district-launch = Launch
expedition-district-return = Extract
expedition-district-distress = Send distress call
expedition-district-distress-tooltip = Shares your ship's rough location with other crews.
expedition-district-distress-cooldown = The transmitter's still cooling down!
expedition-district-distress-no-recipients = No other crews can receive the call!
expedition-district-distress-sent = Distress call sent.
expedition-district-distress-alert =
    { $bearing ->
        [north] Distress call from the north side of the district!
        [south] Distress call from the south side of the district!
        [east] Distress call from the east side of the district!
        [west] Distress call from the west side of the district!
       *[center] Distress call near the district center!
    }
expedition-district-travel = Travel: {$seconds}s
expedition-district-entry-time = Launch cutoff in {$boarding}
expedition-district-exit-time = Expedition ends in {$time}
expedition-district-warning = Ships jump home in 5min, with or without you!
expedition-district-crew-ashore = One of your passengers is still off the ship!
expedition-district-extract = Inbound flights closed. Get aboard now!
expedition-district-ended = Expedition over, ships are heading home.
expedition-district-north = Armed scavengers on the north road near the lab!
expedition-district-south = Armed scavengers on the south road near the surplus store!
expedition-district-west = Armed scavengers on the west road!
expedition-district-east = Armed scavengers on the east road!
expedition-district-unavailable = This ship can't jump right now!
expedition-district-docked = Undock before jumping!
expedition-district-blocked = No clear landing sites!

salvage-dungeon-mod-freight-warehouse = Freight Warehouse
salvage-faction-expedition-patrol = Mercenary Patrol
expedition-squad-contact = Contact, {$direction}!
expedition-squad-eyes = Got one {$direction} of me!
expedition-squad-hostile = Enemy to my {$direction}!
expedition-squad-reload = Reloading, cover me!
expedition-squad-mag = Swapping mags!
expedition-squad-empty = I'm dry!
expedition-squad-clear = Move, you're in my way!
expedition-squad-line = I can't get a shot!
expedition-squad-flank = I'm going wide!
expedition-squad-around = I'll go around!
expedition-squad-push = I'm pushing up!
expedition-squad-moving = Cover me, I'm moving up!

expedition-squad-transmission = {$callsign}, {$message}
expedition-slate-one = Slate One
expedition-slate-two = Slate Two
expedition-slate-three = Slate Three
expedition-slate-four = Slate Four
expedition-rook-one = Rook One
expedition-rook-two = Rook Two
expedition-rook-three = Rook Three
expedition-rook-four = Rook Four
expedition-specops-contact = contact {$direction}.
expedition-specops-visual = eyes on, {$direction}.
expedition-specops-hostile = hostile {$direction} of me.
expedition-specops-reload = reloading, cover my sector.
expedition-specops-mag = changing mags, take my lane.
expedition-specops-masked = clear my line of fire.
expedition-specops-hold = holding fire, no clear shot.
expedition-specops-flank = flanking, keep them busy.
expedition-specops-offset = going wide, stay on overwatch.
expedition-specops-bound = bounding, cover me.
expedition-specops-advance = advancing, hold position.
