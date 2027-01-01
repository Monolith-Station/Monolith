using System.Threading;
using System.Threading.Tasks;
using Content.Server.Database;

namespace Content.Server._WF.SafetyDepositBox;

public sealed partial class SafetyDepositBoxSystem
{
    public async Task<bool> EditStoredBoxAsync(SafetyBoxAdminDetails expected, int? itemId, Guid? newBoxId, CancellationToken cancel)
    {
        var boxId = expected.Box.BoxId;
        if (!_pendingBoxes.Add(boxId))
            return false;

        try
        {
            return await _dbManager.EditSafetyBoxAsync(expected, itemId, newBoxId, cancel);
        }
        finally
        {
            _pendingBoxes.Remove(boxId);
        }
    }
}
