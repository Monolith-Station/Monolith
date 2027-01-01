#if DEBUG || TOOLS
using System.Reflection;
using System.Xml.Linq;
using Robust.Client.UserInterface.Controls;

namespace Content.Client.Debugging.XamlEditor;

/// <summary>Suggest XAML properties without restricting manual input (e.g. attached properties and markup).</summary>
internal sealed class XamlAttributeEditor : BoxContainer
{
    private readonly ItemList _attributes = new() { SetHeight = 120 };
    private readonly LineEdit _key = new() { PlaceHolder = "Attribute", HorizontalExpand = true };
    private readonly LineEdit _value = new() { PlaceHolder = "Value", HorizontalExpand = true };
    private readonly OptionButton _keys = new() { Filterable = true, Visible = false };
    private readonly OptionButton _values = new();
    private readonly Dictionary<string, Type> _properties = new();
    private XElement _node = default!;
    private Type? _type;

    public string Key => _key.Text.Trim();
    public string Value => _value.Text;

    public XamlAttributeEditor()
    {
        Orientation = LayoutOrientation.Vertical;
        AddChild(_attributes);
        AddChild(new BoxContainer { Children = { _key, _keys } });
        AddChild(new BoxContainer { Children = { _value, _values } });
        _attributes.OnItemSelected += args => ChooseKey((string) _attributes[args.ItemIndex].Metadata!);
        _keys.OnItemSelected += args =>
        {
            _attributes.ClearSelected();
            ChooseKey((string) _keys.GetItemMetadata(args.Id)!);
        };
        _key.OnTextChanged += _ =>
        {
            _attributes.ClearSelected();
            UpdateValues();
        };
        _values.OnItemSelected += args => _value.Text = (string) _values.GetItemMetadata(args.Id)!;
    }

    public void Inspect(XElement node, Type? type)
    {
        _node = node;
        _attributes.Clear();
        foreach (var attribute in node.Attributes())
        {
            if (!attribute.IsNamespaceDeclaration && attribute.Name.Namespace == XNamespace.None)
                _attributes.AddItem($"{attribute.Name} = {attribute.Value}", metadata: attribute.Name.LocalName);
        }

        type ??= XamlDocument.ResolveDeclaredType(node.Name);
        if (type != _type)
        {
            _type = type;
            _properties.Clear();
            // XamlX binds attributes to properties, not raw CLR fields. Include inherited and write-only setters.
            foreach (var property in type?.GetProperties(BindingFlags.Instance | BindingFlags.Public) ?? [])
            {
                if (property.SetMethod is not { IsPublic: true } || property.GetIndexParameters().Length != 0 ||
                    typeof(Delegate).IsAssignableFrom(property.PropertyType))
                    continue;

                _properties.TryAdd(property.Name, Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType);
            }
            Populate(_keys, "Attributes…", _properties.Keys.Order(StringComparer.Ordinal));
        }
        _key.Text = _value.Text = "";
        _values.Visible = false;
    }

    private void ChooseKey(string name)
    {
        _key.Text = name;
        _value.Text = (string?) _node.Attribute(name) ?? "";
        UpdateValues();
    }

    private void UpdateValues()
    {
        var type = _properties.GetValueOrDefault(Key);
        if (type == typeof(bool))
            Populate(_values, "Values…", ["True", "False"]);
        else if (type?.IsEnum == true)
            Populate(_values, "Values…", Enum.GetNames(type));
        else
            _values.Visible = false;
    }

    private static void Populate(OptionButton button, string prompt, IEnumerable<string> names)
    {
        button.Clear();
        button.AddItem(prompt);
        button.SetItemDisabled(0, true);
        foreach (var name in names)
        {
            button.AddItem(name);
            button.SetItemMetadata(button.ItemCount - 1, name);
        }
        button.Visible = button.ItemCount > 1;
    }
}
#endif
