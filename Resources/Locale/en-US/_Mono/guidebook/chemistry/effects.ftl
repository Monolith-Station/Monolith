health-scale-display =
    { $deltasign ->
        [-1] { $kind } damage by [color=green]x{ $amount }[/color]
         [0] { $kind } damage by x{ $amount }
         [1] { $kind } damage by [color=red]x{ $amount }[/color]
        *[other] { $kind } damage by x{ $amount }
    }

reagent-effect-guidebook-health-scale =
    { $chance ->
        [1] Multiplies existing { $changes }
       *[other] multiply existing { $changes }
    }

reagent-effect-guidebook-movespeed-split-modifier =
    { $chance ->
        [1] Sets
        *[other] set
    } walking speed to {NATURALFIXED($walkspeed, 3)}x and sprint speed to {NATURALFIXED($sprintspeed, 3)}x for at least {NATURALFIXED($time, 3)}s

reagent-effect-guidebook-claws-growth =
    { $chance ->
        [1] Grows
        *[other] grow
    } claws at { $amount }x the speed while metabolizing

reagent-effect-guidebook-claws-growth-suppression =
    { $chance ->
        [1] Suppresses
        *[other] suppress
    } claw growth