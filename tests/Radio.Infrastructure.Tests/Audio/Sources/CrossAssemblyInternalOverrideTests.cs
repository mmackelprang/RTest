using System.Reflection;
using Radio.Audio.SoundFlow.Sources.Primary;
using Radio.Infrastructure.Audio.Sources.Primary;

namespace Radio.Infrastructure.Tests.Audio.Sources;

/// <summary>
/// ARCH-5b: <see cref="PrimaryAudioSourceBase"/> moved to <c>Radio.Audio.SoundFlow</c>, and two of its
/// <c>internal virtual</c> members are overridden by sources that stayed in <c>Radio.Infrastructure</c>:
/// <c>FilePlayerAudioSource.KeepPlaceOnNextStop</c> (the Bluetooth auto-switch keeps the file's place) and
/// <c>BluetoothAudioSource.PrepareForSwitchAwayAsync</c> (<c>AudioManager</c> calls it before switching away).
/// Overriding an <c>internal</c> member from another assembly works only through
/// <c>InternalsVisibleTo</c>, and a compiler or runtime that did not treat the derived method as the override
/// would compile cleanly and then call the base's no-op through every <see cref="PrimaryAudioSourceBase"/>
/// reference, which is how both are called. These pin that the derived methods occupy the base's slot.
/// </summary>
public class CrossAssemblyInternalOverrideTests
{
  private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

  [Theory]
  [InlineData(typeof(FilePlayerAudioSource), "KeepPlaceOnNextStop")]
  [InlineData(typeof(BluetoothAudioSource), "PrepareForSwitchAwayAsync")]
  public void TheDerivedMethod_OverridesThePrimaryBaseSlot(Type source, string method)
  {
    MethodInfo derived = source.GetMethod(method, Instance, Type.EmptyTypes)!;

    Assert.Equal(source, derived.DeclaringType);
    Assert.Equal(typeof(PrimaryAudioSourceBase), derived.GetBaseDefinition().DeclaringType);
    Assert.NotEqual(typeof(PrimaryAudioSourceBase).Assembly, source.Assembly);
  }
}
