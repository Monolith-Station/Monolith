using System.Linq;
using Content.Server.Administration.Logs;
using Content.Shared.Database;
using Content.Shared.FixedPoint;
using Robust.Shared.Toolshed;

namespace Content.Server._Mono.Administration.Toolshed;

public abstract partial class AuditedToolshedCommand : ToolshedCommand
{
    [Dependency] protected IAdminLogManager AdminLogs = default!;

    protected static string SafeId(string id) => ToolshedInput.ValidId(id) ? id : "<invalid>";

    protected sealed class Audit(IAdminLogManager logs, IInvocationContext ctx, string command,
        LogType type = LogType.AdminCommands, LogImpact impact = LogImpact.Medium) : IDisposable
    {
        private const int DetailLimit = 4;
        private int _succeeded;
        private int _failed;
        private int _partial;
        private int _unchanged;
        private decimal _adjusted;
        public object Actor { get; } = (object?) ctx.Session ?? ctx.User?.ToString() ?? "server console";
        public string Command => command;

        public bool IncludeDetail(bool success) => (success ? ++_succeeded : ++_failed) <= DetailLimit;

        public void Record(EntityUid? target, bool success, EntityUid? result = null)
        {
            if (!IncludeDetail(success))
                return;

            var outcome = success ? "succeeded" : "failed";
            if (result == null)
                logs.Add(type, impact, $"{Actor:actor} {command:command} on {target}: {outcome:outcome}");
            else
                logs.Add(type, impact, $"{Actor:actor} {command:command} on {target}: {outcome:outcome}, result {result}");
        }

        public void RecordAdjustment(EntityUid target, EntityUid solution, FixedPoint2 requested, FixedPoint2 actual)
        {
            _adjusted += (decimal) actual.Double();
            if (actual == 0)
                _unchanged++;
            else if (actual != requested)
                _partial++;

            if (!IncludeDetail(actual != 0))
                return;

            var outcome = actual == 0 ? "unchanged" : actual == requested ? "complete" : "partial";
            logs.Add(type, impact, $"{Actor:actor} {command:command} on {target}, solution {solution}: {outcome:outcome}, actual {actual}u");
        }

        public void Dispose()
        {
            if (_succeeded <= DetailLimit && _failed <= DetailLimit)
                return;

            if (_adjusted != 0 || _unchanged != 0)
                logs.Add(type, impact, $"{Actor:actor} {command:command} totals: {_succeeded - _partial} complete, {_partial} partial, {_unchanged} unchanged, {_failed - _unchanged} failed, actual {_adjusted}u (details limited)");
            else
                logs.Add(type, impact, $"{Actor:actor} {command:command} totals: {_succeeded} succeeded, {_failed} failed (details limited)");
        }
    }

    protected EntityUid Run(IInvocationContext ctx, string command, EntityUid target, Func<EntityUid, bool> apply)
    {
        using var audit = new Audit(AdminLogs, ctx, command);
        audit.Record(target, apply(target));
        return target;
    }

    protected EntityUid[] Run(IInvocationContext ctx, string command, IEnumerable<EntityUid> targets, Func<EntityUid, bool> apply)
    {
        using var audit = new Audit(AdminLogs, ctx, command);
        var entities = targets.ToArray();
        foreach (var target in entities)
            audit.Record(target, apply(target));
        return entities;
    }
}
