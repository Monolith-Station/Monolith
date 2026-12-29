using System.Globalization;
using Content.Shared._Mono.Sensors;
using Robust.Client.UserInterface.Controls;

namespace Content.Client._Mono.Sensors.UI;

public sealed partial class SensorsControl
{
    private struct Prediction<T> where T : struct
    {
        public T? Value;
        private TimeSpan _deadline;

        public void Set(T value, TimeSpan now)
        {
            Value = value;
            _deadline = now + PredictionTimeout;
        }

        public bool Expire(TimeSpan now)
        {
            if (Value == null || now < _deadline)
                return false;

            Value = null;
            return true;
        }
    }

    private sealed class HardwareRow : BoxContainer
    {
        private readonly SensorsControl _owner;
        private readonly Label _description = new() { HorizontalExpand = true, MinWidth = 180, ClipText = true };
        private readonly Button _power = new() { ToggleMode = true, SetWidth = 54 };
        private readonly Button _emit = new() { ToggleMode = true, SetWidth = 64 };
        private readonly Button _auto = new() { ToggleMode = true, SetWidth = 64, Text = Loc.GetString("gunnery-emcon-auto") };
        private readonly LineEdit _bearing = new() { SetWidth = 48 };
        private readonly Label _fixedBearing = new() { MinWidth = 40, FontColorOverride = Color.Gray };
        private readonly Button _left = new() { Text = Loc.GetString("gunnery-emcon-left"), MinWidth = 28 };
        private readonly Button _right = new() { Text = Loc.GetString("gunnery-emcon-right"), MinWidth = 28 };
        private SensorHardwareDto _sensor;
        private float _gridRotation;
        private bool _fireControl;
        private bool _edited;
        private Prediction<bool> _enabled;
        private Prediction<bool> _active;
        private Prediction<bool> _tracking;
        private Prediction<float> _offset;

        private float Offset => _offset.Value ?? _sensor.ArcOffset;
        private float Rotation => _sensor.GridRelativeArc ? _gridRotation : 0f;
        private float Bearing => Normalize(90f - Offset - Rotation);

        public HardwareRow(SensorsControl owner, SensorHardwareDto sensor)
        {
            _owner = owner;
            _sensor = sensor;
            Orientation = LayoutOrientation.Horizontal;
            HorizontalExpand = true;
            Margin = new Thickness(0, 1);
            AddChild(_description);
            AddChild(_power);
            AddChild(_emit);
            AddChild(_auto);
            AddChild(_bearing);
            AddChild(_left);
            AddChild(_right);
            AddChild(_fixedBearing);
            _power.OnPressed += _ => Toggle(new SensorsSetEmconMessage { Enabled = _power.Pressed });
            _emit.OnPressed += _ => Toggle(new SensorsSetEmconMessage { ActiveMode = _emit.Pressed });
            _auto.OnPressed += _ => Toggle(new SensorsSetEmconMessage { AutoTrack = _auto.Pressed });
            _bearing.OnTextChanged += _ => _edited = true;
            _bearing.OnTextEntered += _ => CommitBearing();
            _bearing.OnFocusExit += _ => CommitBearing();
            _left.OnPressed += _ => SetOffset(Offset + 15f);
            _right.OnPressed += _ => SetOffset(Offset - 15f);
        }

        public void UpdateSensor(SensorHardwareDto sensor, SensorsBuiState state)
        {
            if (_description.Text == null || _sensor.Name != sensor.Name || _sensor.SensorType != sensor.SensorType ||
                _sensor.TransmitWatts != sensor.TransmitWatts || _sensor.Sensitivity != sensor.Sensitivity)
            {
                var type = Loc.GetString($"gunnery-emcon-sensor-{sensor.SensorType}");
                _description.Text = sensor.SensorType == SensorType.ActiveRadar
                    ? Loc.GetString("gunnery-emcon-sensor-info-emitter", ("name", sensor.Name), ("type", type), ("output", sensor.TransmitWatts))
                    : Loc.GetString("gunnery-emcon-sensor-info-passive", ("name", sensor.Name), ("type", type), ("sensitivity", sensor.Sensitivity));
            }

            _sensor = sensor;
            _gridRotation = state.GridWorldRotationDegrees;
            _fireControl = state.FireControl;
            if (_enabled.Value == sensor.Enabled)
                _enabled.Value = null;
            if (_active.Value == sensor.ActiveMode)
                _active.Value = null;
            if (_tracking.Value == sensor.AutoTrack)
                _tracking.Value = null;
            if (_offset.Value is { } offset && MathF.Abs(MathF.IEEERemainder(offset - sensor.ArcOffset, 360f)) < 0.01f)
                _offset.Value = null;
            Refresh();
        }

        public bool ExpirePredictions(TimeSpan now)
        {
            if (!(_enabled.Expire(now) | _active.Expire(now) | _tracking.Expire(now) | _offset.Expire(now)))
                return false;
            Refresh();
            return true;
        }

        private void Toggle(SensorsSetEmconMessage message)
        {
            var now = _owner._gameTiming.RealTime;
            if (message.Enabled is { } enabled)
                _enabled.Set(enabled, now);
            if (message.ActiveMode is { } active)
                _active.Set(active, now);
            if (message.AutoTrack is { } tracking)
                _tracking.Set(tracking, now);
            message.Sensor = _sensor.Entity;
            Refresh();
            _owner.UpdateDisplay();
            _owner.OnEmcon?.Invoke(message);
        }

        private void Refresh()
        {
            _description.FontColorOverride = _sensor.Powered ? Color.Lime : Color.OrangeRed;
            _power.Pressed = _enabled.Value ?? _sensor.Enabled;
            _power.Text = Loc.GetString(_power.Pressed ? "gunnery-emcon-on" : "gunnery-emcon-off");
            _power.Modulate = !_sensor.Powered ? Color.OrangeRed : _power.Pressed ? Color.LightGreen : Color.LightGray;
            _emit.Visible = _sensor.SensorType == SensorType.ActiveRadar;
            _emit.Pressed = _active.Value ?? _sensor.ActiveMode;
            _emit.Text = Loc.GetString(_emit.Pressed ? "gunnery-emcon-emit" : "gunnery-emcon-standby");
            _emit.Disabled = !_power.Pressed || !_sensor.Powered;
            _emit.Modulate = _emit.Disabled ? Color.Gray : _emit.Pressed ? Color.LightGreen : Color.LightBlue;
            _auto.Pressed = _tracking.Value ?? _sensor.AutoTrack;
            _auto.Visible = _owner.AllowAutoTrack && _sensor.CanAutoTrack && (_fireControl || _auto.Pressed);
            _auto.Modulate = _auto.Pressed ? Color.LightGreen : Color.LightGray;
            var directional = _sensor.ArcDegrees < 360f;
            _bearing.Visible = _left.Visible = _right.Visible = directional && _sensor.ArcConfigurable;
            _fixedBearing.Visible = directional && !_sensor.ArcConfigurable;
            _left.Disabled = _right.Disabled = _auto.Pressed;
            _bearing.Editable = !_auto.Pressed;
            if (_auto.Pressed)
                _edited = false;
            if (_fixedBearing.Visible)
                _fixedBearing.Text = Loc.GetString("gunnery-emcon-bearing", ("value", BearingText()));
            if (_bearing.Visible && (!_bearing.HasKeyboardFocus() || _auto.Pressed))
                _bearing.Text = BearingText();
        }

        public void AddArc(SensorsArcDisplay display)
        {
            if (_power.Pressed && _sensor.Powered && _sensor.ArcDegrees < 360f)
                display.AddArc(Bearing, _sensor.ArcDegrees, _sensor.SensorType, _emit.Pressed);
        }

        private string BearingText() => (MathF.Round(Bearing) % 360f).ToString(CultureInfo.CurrentCulture);

        private void CommitBearing()
        {
            if (!_edited || _auto.Pressed || !_owner._hardware.ContainsKey(_sensor.Entity))
                return;

            _edited = false;
            if (float.TryParse(_bearing.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) && float.IsFinite(value))
                SetOffset(90f - Normalize(value) - Rotation);
            else
                _bearing.Text = BearingText();
        }

        private void SetOffset(float value)
        {
            var offset = Normalize(value);
            _offset.Set(offset, _owner._gameTiming.RealTime);
            _bearing.Text = BearingText();
            _owner.UpdateDisplay();
            _owner.OnArc?.Invoke(new SensorsSetArcMessage { Sensor = _sensor.Entity, ArcOffsetDegrees = offset });
        }

        private static float Normalize(float degrees) => (degrees % 360f + 360f) % 360f;
    }
}
