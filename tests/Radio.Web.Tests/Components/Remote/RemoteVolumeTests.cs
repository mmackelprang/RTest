using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Radio.Web.Components.Remote;

namespace Radio.Web.Tests.Components.Remote;

/// <summary>The volume bar: a finger on it always wins, and lets go of it cleanly.</summary>
public class RemoteVolumeTests : TestContext
{
  private readonly FakeTimeProvider _time = new();
  private readonly List<int> _sent = [];

  public RemoteVolumeTests() => Services.AddSingleton<TimeProvider>(_time);

  private IRenderedComponent<RemoteVolume> Bar(int value = 40, bool muted = false, Action? onMute = null) =>
    RenderComponent<RemoteVolume>(p => p.Add(v => v.Value, value).Add(v => v.IsMuted, muted)
      .Add(v => v.OnSet, (int v) => _sent.Add(v)).Add(v => v.OnToggleMute, () => onMute?.Invoke()));

  private static string? Shown(IRenderedComponent<RemoteVolume> bar) => bar.Find("input").GetAttribute("value");

  /// <summary>Steps the fake clock until what was still to be sent has gone and the bar shows the console's value.</summary>
  private void Settle(IRenderedComponent<RemoteVolume> bar, string value)
  {
    for (var i = 0; i < 200 && Shown(bar) != value; i++)
    {
      _time.Advance(RemoteVolume.SendEvery);
      Thread.Sleep(5);
    }

    Shown(bar).Should().Be(value);
  }

  [Fact]
  public void Dragging_SendsAtMostOneVolumeEvery150ms_AndAlwaysTheLast()
  {
    var bar = Bar();

    for (var v = 41; v <= 50; v++)
    {
      bar.Find("input").Input(v.ToString());
    }

    _sent.Should().Equal(41);
    _time.Advance(TimeSpan.FromMilliseconds(149));
    _sent.Should().Equal(41);
    _time.Advance(TimeSpan.FromMilliseconds(1));
    bar.WaitForAssertion(() => _sent.Should().Equal(41, 50));
  }

  [Fact]
  public void AConsoleChangeDuringADrag_DoesNotMoveTheBar()
  {
    var bar = Bar();
    bar.Find("input").Input("60");

    bar.SetParametersAndRender(p => p.Add(v => v.Value, 10));

    Shown(bar).Should().Be("60");
    bar.Find(".rm-volume-value").TextContent.Should().Be("60");
  }

  [Fact]
  public void AfterTheDrag_TheConsolesValueWins()
  {
    var bar = Bar();
    bar.Find("input").Input("60");
    bar.Find("input").Change("60");
    bar.SetParametersAndRender(p => p.Add(v => v.Value, 55));

    Settle(bar, "55");
  }

  [Fact]
  public void LettingGoWhereItStarted_StillEndsTheDrag()
  {
    // The browser raises no "change" when the value is back where it was, only the pointer's release.
    var bar = Bar();
    bar.Find("input").Input("41");
    bar.Find("input").Input("40");
    bar.Find("input").PointerUp();
    bar.SetParametersAndRender(p => p.Add(v => v.Value, 70));

    Settle(bar, "70");
  }

  [Theory]
  [InlineData(true, "Unmute", "volume_off")]
  [InlineData(false, "Mute", "volume_up")]
  public void SpeakerButton_TogglesMute_AndShowsIt(bool muted, string label, string icon)
  {
    var toggled = 0;
    var bar = Bar(muted: muted, onMute: () => toggled++);

    var button = bar.Find("button");
    button.Click();

    button.GetAttribute("aria-label").Should().Be(label);
    button.TextContent.Should().Contain(icon);
    toggled.Should().Be(1);
  }
}
