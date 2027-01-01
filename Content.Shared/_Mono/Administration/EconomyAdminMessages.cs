using Content.Shared.Eui;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Administration;

[Serializable, NetSerializable]
public sealed record EconomyAdminBankRow(int Slot, string Name, int Balance, bool Selected, bool Ironman);

[Serializable, NetSerializable]
public sealed record EconomyAdminBoxRow(Guid BoxId, int Slot, string OwnerName, string? Nickname, string Prototype,
    int Items, int? WithdrawnRound, bool Deposited);

[Serializable, NetSerializable]
public sealed record EconomyAdminItemRow(int Id, string? Prototype);

[Serializable, NetSerializable]
public sealed class EconomyAdminState : EuiStateBase
{
    public int Revision;
    public Guid? Owner;
    public string? Name;
    public EconomyAdminBankRow[] Bank = [];
    public EconomyAdminBoxRow[] Boxes = [];
    public Guid? SelectedBox;
    public EconomyAdminItemRow[] Items = [];
    public bool HasEarlierBoxes;
    public bool HasMoreBoxes;
    public bool HasEarlierItems;
    public bool HasMoreItems;
    public string? Status;
    public bool RefreshFailed;
}

[Serializable, NetSerializable]
public sealed class EconomyAdminLookup(string target) : EuiMessageBase
{
    public string Target = target;
}

[Serializable, NetSerializable]
public sealed class EconomyAdminRefresh(int revision) : EuiMessageBase
{
    public int Revision = revision;
}

[Serializable, NetSerializable]
public sealed class EconomyAdminBoxSelect(int revision, Guid boxId) : EuiMessageBase
{
    public int Revision = revision;
    public Guid BoxId = boxId;
}

[Serializable, NetSerializable]
public sealed class EconomyAdminPage(int revision, bool items, bool next) : EuiMessageBase
{
    public int Revision = revision;
    public bool Items = items;
    public bool Next = next;
}

[Serializable, NetSerializable]
public sealed class EconomyAdminBankAdjust(int revision, int slot, int delta, string reason) : EuiMessageBase
{
    public int Revision = revision;
    public int Slot = slot;
    public int Delta = delta;
    public string Reason = reason;
}

[Serializable, NetSerializable]
public sealed class EconomyAdminBoxEdit(int revision, Guid boxId, int? itemId, string reason) : EuiMessageBase
{
    public int Revision = revision;
    public Guid BoxId = boxId;
    public int? ItemId = itemId;
    public string Reason = reason;
}
