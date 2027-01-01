using Robust.Shared.Utility;

namespace Content.Client.SurveillanceCamera;

public sealed class SurveillanceCameraMonitorSystem : EntitySystem
{
    public override void Update(float frameTime)
    {
        var query = EntityQueryEnumerator<ActiveSurveillanceCameraMonitorVisualsComponent>();

        while (query.MoveNext(out var uid, out var comp))
        {
            comp.TimeLeft -= frameTime;

            if (comp.TimeLeft <= 0)
            {
                comp.OnFinish?.Invoke();

                RemCompDeferred<ActiveSurveillanceCameraMonitorVisualsComponent>(uid);
            }
        }
    }

    public void AddTimer(EntityUid uid, Action onFinish)
    {
        var comp = EnsureComp<ActiveSurveillanceCameraMonitorVisualsComponent>(uid);
        comp.TimeLeft = ActiveSurveillanceCameraMonitorVisualsComponent.SwitchDuration; // Mono
        comp.OnFinish = onFinish;
    }

    // Mono
    public void RemoveTimer(EntityUid uid)
    {
        if (!TryComp<ActiveSurveillanceCameraMonitorVisualsComponent>(uid, out var comp))
            return;

        comp.OnFinish = null;
        RemCompDeferred<ActiveSurveillanceCameraMonitorVisualsComponent>(uid);
    }
}
