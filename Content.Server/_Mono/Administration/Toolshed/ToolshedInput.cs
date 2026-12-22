using System.Linq;
using Robust.Shared.ContentPack;
using Robust.Shared.Toolshed;
using Robust.Shared.Toolshed.Errors;
using Robust.Shared.Utility;

namespace Content.Server._Mono.Administration.Toolshed;

internal static class ToolshedInput
{
    private sealed class ToolshedInputError(string key) : ConError
    {
        public override FormattedMessage DescribeInner() => FormattedMessage.FromUnformatted(Loc.GetString(key));
    }

    public static void ReportInputError(this IInvocationContext ctx, string key)
    {
        if (!ctx.HasErrors)
            ctx.ReportError(new ToolshedInputError(key));
    }

    public static bool ValidId(string id) => id is { Length: > 0 and <= 64 } &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.');

    public static bool ValidSound(IResourceManager resources, string path)
    {
        if (path is not { Length: <= 256 } || !path.StartsWith("/Audio/", StringComparison.Ordinal) ||
            !path.EndsWith(".ogg", StringComparison.Ordinal) || path.Contains("..", StringComparison.Ordinal) ||
            path.Any(c => char.IsControl(c) || c is '\\' or ':'))
            return false;

        var resource = new ResPath(path);
        return resource.Clean() == resource && resources.ContentFileExists(resource);
    }
}
