using Content.Shared.Parallax.Biomes;

namespace Content.Server.Parallax;

public sealed partial class BiomeSystem
{
    private void RecordInitialState(EntityUid uid, BiomeComponent biome)
    {
        if (Prototype(uid) is not { } prototype)
            return;

        try
        {
            var initial = new List<IComponent>(EntityManager.ComponentCount(uid));
            foreach (var component in EntityManager.GetComponents(uid))
            {
                var registration = Factory.GetRegistration(component.GetType());
                if (registration.Unsaved || component is TransformComponent)
                    continue;

                if (prototype.Components.TryGetValue(registration.Name, out var entry) &&
                    _biomeSerialization.DataFieldEquals(component, entry.Component))
                    initial.Add(entry.Component);
                else
                    initial.Add(_biomeSerialization.CreateCopy(component, skipHook: true, notNullableOverride: true));
            }
            biome.InitialState[uid] = initial;
        }
        catch (Exception e)
        {
            Log.Debug($"Retaining {ToPrettyString(uid)}: {e.Message}");
        }
    }

    private bool IsPristine(EntityUid uid, BiomeComponent biome)
    {
        if (!biome.InitialState.TryGetValue(uid, out var initial))
            return false;

        try
        {
            var count = 0;
            foreach (var component in EntityManager.GetComponents(uid))
                if (component is not TransformComponent && !Factory.GetRegistration(component.GetType()).Unsaved)
                    count++;
            if (count != initial.Count)
                return false;

            foreach (var component in initial)
                if (!EntityManager.TryGetComponent(uid, component.GetType(), out var current) ||
                    !_biomeSerialization.DataFieldEquals(current, component))
                    return false;
            return true;
        }
        catch (Exception e)
        {
            Log.Debug($"Retaining {ToPrettyString(uid)}: {e.Message}");
            return false;
        }
    }
}
