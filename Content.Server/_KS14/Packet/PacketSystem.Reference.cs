using System.Globalization;
using System.Text.RegularExpressions;
using Content.Server._KS14.Packet.Components;

namespace Content.Server._KS14.Packet;

public sealed partial class PacketSystem
{
    [GeneratedRegex(@"(?<![\w$])[\p{L}_$][\w$]*")]
    private static partial Regex ReferenceTokens();

    // Expand against the current round's addresses and frequencies without changing the saved script.
    private string FormatReferences(string command)
    {
        return ReferenceTokens().Replace(command, match =>
        {
            var token = match.Value;
            if (_frequencies.TryGetValue(token, out var frequency))
                return frequency.ToString(CultureInfo.InvariantCulture);

            if (!token.StartsWith("REF_", StringComparison.Ordinal))
                return token;

            var query = EntityQueryEnumerator<PacketReferenceComponent, PacketNetworkComponent>();
            while (query.MoveNext(out _, out var reference, out var network))
            {
                if (token.AsSpan(4).SequenceEqual(reference.RefName) && !string.IsNullOrEmpty(network.Address))
                    return network.Address;
            }

            return token;
        });
    }
}
