using System.Linq.Expressions;

namespace Content.Server.Database;

public sealed record SafetyDepositBoxSummary(
    int Id,
    Guid BoxId,
    Guid OwnerUserId,
    int CharacterIndex,
    string OwnerName,
    string? Nickname,
    string ProtoId,
    DateTime PurchaseDate,
    DateTime? LastWithdrawn,
    int? LastWithdrawnRoundId,
    int ItemCount)
{
    public const int PageSize = 10;
    private const int MaxTextLength = 64;

    internal static Expression<Func<WayfarerSafetyDepositBox, SafetyDepositBoxSummary>> Projection { get; } =
        box => new SafetyDepositBoxSummary(
            box.Id,
            box.BoxId,
            box.OwnerUserId,
            box.CharacterIndex,
            box.OwnerName.Substring(0, MaxTextLength),
            box.Nickname == null ? null : box.Nickname.Substring(0, MaxTextLength),
            box.ProtoId.Substring(0, MaxTextLength),
            box.PurchaseDate,
            box.LastWithdrawn,
            box.LastWithdrawnRoundId,
            box.Items.Count);
}
