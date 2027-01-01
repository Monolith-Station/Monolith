sensor-monitoring-window-title = Sensor Monitoring Console

# Mono
sensor-monitoring-value-display = {$unit ->
    [PressureKpa] { PRESSURE($value) }
    [PowerW] { POWERWATTS($value) }
    [EnergyJ] { POWERJOULES($value) }
    [TemperatureK] { TOSTRING($value, "N3") } K
    [Ratio] { NATURALPERCENT($value, 2) }
    [Moles] { TOSTRING($value, "N3") } mol
    *[Other] { NATURALFIXED($value, 3) }
}

# ({ TOSTRING(SUB($value, 273.15), "N3") } °C)
