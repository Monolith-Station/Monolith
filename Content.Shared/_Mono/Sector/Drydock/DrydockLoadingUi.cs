using Content.Shared._Mono.Sector.Datums;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Sector.Drydock;

[Serializable, NetSerializable]
public enum LoadSource : byte
{
    Purchase,
    Stock,
}

[Serializable, NetSerializable]
public sealed record LoadRequest(string TargetId, string OfferId, LoadSource Source, int Quantity, string? StockId);

[Serializable, NetSerializable]
public sealed record LoadCost(int Cash, int Fee, Dictionary<StrategicResource, int> Resources);

[Serializable, NetSerializable]
public sealed record LoadTarget(string Id, string Kind, string Host, int X, int Y, int Width, int Height,
    string? Installed, int Quantity, int Capacity, bool Infinite, bool Editable,
    string Group = "", int GridX = 0, int GridY = 0, string? Chamber = null, bool ChamberSpent = false,
    int Spent = 0, bool Mixed = false, float? FuelAmount = null, float? FuelCapacity = null,
    bool Removable = false, string? Detail = null, string? Hover = null,
    bool Discard = false, int? ReactorRefitParts = null);

[Serializable, NetSerializable]
public sealed record DrydockSupplyEntry(string Token, string Detail, string? Hover);

[Serializable, NetSerializable]
public sealed class DrydockUnloadMessage : BoundUserInterfaceMessage
{
    public string HullId = string.Empty;
    public Guid Revision;
    public string TargetId = string.Empty;
}

[Serializable, NetSerializable]
public sealed record LoadChoice(string TargetId, string OfferId, string Product, LoadSource Source, string? StockId,
    int Available, string Unit, LoadCost Cost);

[Serializable, NetSerializable]
public sealed class DrydockQuoteRequest : BoundUserInterfaceMessage
{
    public string HullId = string.Empty;
    public Guid Revision;
    public List<LoadRequest> Requests = [];
}

[Serializable, NetSerializable]
public sealed class DrydockQuoteMessage : BoundUserInterfaceMessage
{
    public string HullId = string.Empty;
    public Guid Revision;
    public Guid Quote;
    public List<LoadCost> Costs = [];
    public string Payer = string.Empty;
    public string Error = string.Empty;
}

[Serializable, NetSerializable]
public sealed class DrydockConfirmMessage : BoundUserInterfaceMessage
{
    public string HullId = string.Empty;
    public Guid Revision;
    public Guid Quote;
}
