using System.Numerics;
using Content.Client._Mono.FireControl.UI;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Timing;

namespace Content.Client.Shuttles.UI;

public sealed partial class ShuttleConsoleWindow
{
    private GunnerySidebar? _gunnerySidebar;
    private bool _placeGunnerySidebar;

    private void UpdateGunnerySidebar()
    {
        if (GunneryWeapons is not { } weapons)
            return;

        if (_gunnerySidebar == null)
        {
            _gunnerySidebar = new GunnerySidebar(this, weapons) { Visible = false };
            AddChild(_gunnerySidebar);
        }

        var show = _mode == ShuttleConsoleMode.Nav && weapons.Visible;
        if (_gunnerySidebar.Visible == show)
            return;

        _gunnerySidebar.Visible = show;
        _placeGunnerySidebar = show;
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);
        CheckSurveyPilot();
        if (!_placeGunnerySidebar || _gunnerySidebar is not { IsArrangeValid: true } sidebar || Parent == null)
            return;

        _placeGunnerySidebar = false;
        var leftSpace = Math.Clamp(Parent.Width - Width, 0f, sidebar.PanelWidth);
        if (Position.X < leftSpace)
            LayoutContainer.SetPosition(this, new Vector2(leftSpace, Position.Y));
    }

    private sealed class GunnerySidebar : Control
    {
        private ShuttleConsoleWindow _window;
        private GunneryWeaponsPanel _weapons;

        public float PanelWidth => _weapons.DesiredSize.X;

        public GunnerySidebar(ShuttleConsoleWindow window, GunneryWeaponsPanel weapons)
        {
            _window = window;
            _weapons = weapons;
            MouseFilter = MouseFilterMode.Ignore;
            AddChild(weapons);
        }

        protected override Vector2 MeasureOverride(Vector2 availableSize)
        {
            _weapons.Measure(availableSize);
            return Vector2.Zero;
        }

        protected override Vector2 ArrangeOverride(Vector2 finalSize)
        {
            var nav = _window.NavContainer;
            var top = nav.GlobalPosition.Y - _window.GlobalPosition.Y + 4;
            _weapons.Arrange(UIBox2.FromDimensions(-PanelWidth, top, PanelWidth, MathF.Max(0, nav.Height - 8)));
            return finalSize;
        }
    }
}
