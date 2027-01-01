using System.Linq;
using NUnit.Framework;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Reflection;
using Robust.Shared.Serialization.Manager;

namespace Content.Tests.Shared._Mono.Persistence;

[TestFixture]
public sealed class EntitySaveFieldTests : ContentUnitTest
{
    [Test]
    public void SavedComponentsDontUseReservedTypeKey()
    {
        var serialization = IoCManager.Resolve<ISerializationManager>();
        serialization.Initialize();
        var reflection = IoCManager.Resolve<IReflectionManager>();
        var collisions = reflection.FindTypesWithAttribute<RegisterComponentAttribute>()
            .Where(type => !type.IsDefined(typeof(UnsavedComponentAttribute), inherit: true) &&
                serialization.TryGetVariableType(type, "type", out _))
            .Select(type => type.FullName)
            .OrderBy(name => name)
            .ToArray();

        Assert.That(collisions, Is.Empty, "Entity saves reserve 'type' for the component name. Use a different DataField key.");
    }
}
