### Gravity Generator

## UI

gravity-generator-window-title = Gravity Generator

## UI field names

gravity-generator-window-status = Status:
gravity-generator-window-power = Power:
gravity-generator-window-eta = ETA:
gravity-generator-window-charge = Charge:

## UI statuses
gravity-generator-window-status-fully-charged = Fully Charged
gravity-generator-window-status-off = Off
gravity-generator-window-status-charging = Charging
gravity-generator-window-status-discharging = Discharging

## UI Power Buttons
gravity-generator-window-power-on = On
gravity-generator-window-power-off = Off
gravity-generator-window-power-label = { $draw } / { $max } W

## UI ETA label

gravity-generator-window-eta-none = N/A
gravity-generator-window-eta-value = { TOSTRING($left, "m\\:ss") }

## pzn: mass limit examine
## yes i know shuttle mass is actually in kilograms but shhhhhhh dont tell anyone
gravity-generator-examine-max-mass = It's rated to hold [color=yellow]{ $mass }[/color] tons of shuttle aloft.
gravity-generator-examine-load-docked = Docked cluster: [color={ $color }]{ $fraction } tons[/color]
gravity-generator-examine-load = This ship: [color={ $color }]{ $fraction } tons[/color]
gravity-generator-examine-fine = [color=green]You should be fine to go planet-faring.[/color]
gravity-generator-examine-overloaded = [color=orange]You're going to need more gravity generators to land safely.[/color]
gravity-generator-examine-duned = [color=red]This is a lost cause to land safely.{ $docked ->
    [true] { " " }Maybe undocking might help.
   *[false] { "" }
    }[/color]

gravity-generator-descent-title = are you shore
gravity-generator-descent-warning =
    Your console beeps that your ship's gravity generators are over-capacity. [bold]Landing right now is effectively a death sentence.[/bold]
gravity-generator-descent-question = Knowing this, do you want to land anyways?
gravity-generator-descent-confirm = Land anyway
gravity-generator-ascent-warning = You hear your gravgens starting to collapse as you prepare to lift off. Unfortunately, you value your life enough to not do something as dumb as this.
