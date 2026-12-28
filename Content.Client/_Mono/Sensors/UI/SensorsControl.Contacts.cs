using System.Globalization;
using Content.Shared._Mono.Sensors;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Input;
using Robust.Shared.Prototypes;

namespace Content.Client._Mono.Sensors.UI;

public sealed partial class SensorsControl
{
    [Dependency] private IPrototypeManager _prototypes = default!;
    private readonly Dictionary<NetEntity, ContactRow> _contacts = new();
    private readonly Dictionary<SensorContactFlags, string> _sourceNames = new();
    private readonly List<SensorContactDto> _ordered = new();
    private readonly Dictionary<Label, string> _headers = new();
    private Label _sortHeader = default!;
    private bool _descending;
    private string _filter = string.Empty;

    private void SetupContacts()
    {
        ContactSearch.OnTextChanged += args =>
        {
            _filter = args.Text.Trim();
            UpdateContacts();
        };
        _sortHeader = RangeHeader;
        foreach (var header in new[] { RangeHeader, RcsHeader, IrHeader, EmHeader })
        {
            _headers.Add(header, header.Text ?? string.Empty);
            header.MouseFilter = MouseFilterMode.Stop;
            header.DefaultCursorShape = CursorShape.Hand;
            header.OnKeyBindDown += args =>
            {
                if (args.Function != EngineKeyFunctions.UIClick)
                    return;
                _descending = header == _sortHeader ? !_descending : header != RangeHeader;
                _sortHeader = header;
                UpdateHeaders();
                UpdateContacts();
                args.Handle();
            };
        }
        UpdateHeaders();
    }

    private void UpdateHeaders()
    {
        foreach (var (header, name) in _headers)
        {
            header.Text = header == _sortHeader
                ? Loc.GetString(_descending ? "gunnery-emcon-descending" : "gunnery-emcon-ascending", ("name", name))
                : name;
        }
    }

    private float SortValue(SensorContactDto contact)
    {
        if (_sortHeader == RcsHeader)
            return contact.Rcs;
        if (_sortHeader == IrHeader)
            return contact.IrSignature;
        return _sortHeader == EmHeader ? contact.ActiveRadarWatts : contact.Range;
    }

    private int CompareContacts(SensorContactDto a, SensorContactDto b)
    {
        var result = SortValue(a).CompareTo(SortValue(b));
        if (result == 0)
            return a.Target.Id.CompareTo(b.Target.Id);
        return _descending ? -result : result;
    }

    private void UpdateContacts()
    {
        if (_state == null)
            return;

        _ordered.Clear();
        _ordered.AddRange(_state.Contacts);
        _ordered.Sort(CompareContacts);
        var now = _gameTiming.CurTime;
        for (var i = 0; i < _ordered.Count; i++)
        {
            var contact = _ordered[i];
            if (!_contacts.TryGetValue(contact.Target, out var row))
            {
                row = new ContactRow(this, contact.Target);
                _contacts.Add(contact.Target, row);
                ContactsBox.AddChild(row);
            }

            if (ContactsBox.Children[i] != row)
                row.SetPositionInParent(i);
            var sources = SourceNames(contact.Sources);
            row.Visible = _filter.Length == 0 || sources.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                contact.Name?.Contains(_filter, StringComparison.OrdinalIgnoreCase) == true ||
                contact.Target.ToString().Contains(_filter, StringComparison.OrdinalIgnoreCase);
            if (row.Visible)
                row.UpdateContact(contact, sources, IsStale(contact, now), _state.FireControl, contact.Target == _lockedTarget);
        }

        while (ContactsBox.ChildCount > _ordered.Count)
        {
            var removed = (ContactRow)ContactsBox.Children[ContactsBox.ChildCount - 1];
            _contacts.Remove(removed.Target);
            ContactsBox.RemoveChild(removed);
        }
    }

    internal static bool IsStale(SensorContactDto contact, TimeSpan now)
    {
        return (contact.Sources & SensorContactFlags.Lost) != 0 ||
               (now - contact.LastSeen).TotalSeconds > (contact.IsDatalink ? 6 : 2);
    }

    private string SourceNames(SensorContactFlags flags)
    {
        if (_sourceNames.TryGetValue(flags, out var names))
            return names;

        var parts = new List<string>(5);
        if ((flags & (SensorContactFlags.ActiveRadar | SensorContactFlags.Decoy)) != 0)
            parts.Add(Loc.GetString("gunnery-emcon-source-active"));
        if ((flags & SensorContactFlags.PassiveRadar) != 0)
            parts.Add(Loc.GetString("gunnery-emcon-source-passive"));
        if ((flags & SensorContactFlags.Infrared) != 0)
            parts.Add(Loc.GetString("gunnery-emcon-infrared"));
        if ((flags & SensorContactFlags.Visual) != 0)
            parts.Add(Loc.GetString("gunnery-emcon-source-visual"));
        if ((flags & SensorContactFlags.Datalink) != 0)
            parts.Add(Loc.GetString("gunnery-emcon-source-link"));
        names = parts.Count == 0 ? Loc.GetString("gunnery-emcon-unknown") : string.Join('/', parts);
        _sourceNames.Add(flags, names);
        return names;
    }

    private sealed class ContactRow : ContainerButton
    {
        private static readonly StyleBoxFlat Hover = new() { BackgroundColor = Color.FromHex("#21384A") };
        private static readonly StyleBoxFlat Normal = new() { BackgroundColor = Color.Transparent };
        private static readonly Color LockedColor = Color.FromHex("#FF77FF");
        private static readonly Color DatalinkColor = Color.FromHex("#FFAA33");
        private static readonly Color IlluminatorColor = Color.FromHex("#4488FF");
        private readonly Label[] _cells = new Label[7];
        private readonly string _unknown = Loc.GetString("gunnery-emcon-unknown");
        private IPrototypeManager _prototypes;
        public NetEntity Target { get; }

        public ContactRow(SensorsControl owner, NetEntity target)
        {
            _prototypes = owner._prototypes;
            Target = target;
            HorizontalExpand = true;
            Margin = new Thickness(0, 1);
            Mode = ActionMode.Press;
            StyleBoxOverride = Normal;
            var content = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Horizontal, MouseFilter = MouseFilterMode.Ignore };
            AddChild(content);
            ReadOnlySpan<int> widths = [80, 80, 130, 110, 120, 110, 0];
            for (var i = 0; i < widths.Length; i++)
            {
                _cells[i] = new Label
                {
                    MinWidth = widths[i],
                    HorizontalExpand = i == widths.Length - 1,
                    HorizontalAlignment = HAlignment.Left,
                    MouseFilter = MouseFilterMode.Ignore,
                };
                content.AddChild(_cells[i]);
            }
            OnMouseEntered += _ => StyleBoxOverride = Hover;
            OnMouseExited += _ => StyleBoxOverride = Normal;
            OnPressed += _ => owner.OnContactLock?.Invoke(Target);
        }

        public void UpdateContact(SensorContactDto contact, string sources, bool stale, bool fireControl, bool locked)
        {
            Disabled = !fireControl || !contact.HasRadarReturn;
            DefaultCursorShape = Disabled ? CursorShape.Arrow : CursorShape.Hand;
            var status = stale ? "gunnery-emcon-stale" : contact.IsIlluminator ? "gunnery-emcon-illuminator" :
                contact.IsDatalink ? "gunnery-emcon-linked" : null;
            var tooltip = status == null ? null : Loc.GetString(status);
            if (contact.Emitters is { Length: > 0 } emitters)
            {
                foreach (var emitter in emitters)
                {
                    if (!_prototypes.TryIndex(emitter, out var proto))
                        continue;
                    var line = Loc.GetString("gunnery-emcon-emitter", ("name", proto.Name));
                    tooltip = tooltip == null ? line : tooltip + "\n" + line;
                }
            }
            ToolTip = tooltip;
            var color = stale ? Color.Red : locked ? LockedColor : contact.IsIlluminator ? IlluminatorColor : contact.IsDatalink ? DatalinkColor : Color.Lime;
            foreach (var cell in _cells)
                cell.FontColorOverride = color;
            _cells[0].Text = Loc.GetString("gunnery-emcon-distance", ("value", MathF.Round(contact.Range)));
            _cells[1].Text = Loc.GetString("gunnery-emcon-bearing", ("value", MathF.Round(contact.BearingDegrees) % 360f));
            _cells[2].Text = sources;
            _cells[3].Text = contact.Rcs > 0 ? Loc.GetString("gunnery-emcon-area", ("value", MathF.Round(contact.Rcs))) : _unknown;
            _cells[4].Text = contact.IrSignature > 0 ? contact.IrSignature.ToString("F0", CultureInfo.CurrentCulture) : _unknown;
            _cells[5].Text = contact.ActiveRadarWatts > 0 ? Loc.GetString("gunnery-emcon-ars-value", ("output", contact.ActiveRadarWatts)) : _unknown;
            _cells[6].Text = contact.Name ?? Target.ToString();
        }
    }
}
