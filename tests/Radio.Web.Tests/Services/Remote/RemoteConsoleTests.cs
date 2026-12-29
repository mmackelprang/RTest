using System.Net;
using FluentAssertions;
using Radio.Web.Models;
using Radio.Web.Tests.TestHelpers;

namespace Radio.Web.Tests.Services.Remote;

/// <summary>What one phone knows of the console, and how it asks for things.</summary>
public class RemoteConsoleTests
{
  private readonly RemoteConsoleRig _rig = new();

  [Fact]
  public async Task Start_ReadsPlaybackNowPlayingSourceAndSleep()
  {
    _rig.Sleeping(true);

    await _rig.Console.StartAsync();

    _rig.Console.IsReachable.Should().BeTrue();
    _rig.Console.NowPlaying!.Title.Should().Be("Gold");
    _rig.Console.Source!.Type.Should().Be("Spotify");
    _rig.Console.VolumePercent.Should().Be(40);
    _rig.Console.IsAsleep.Should().BeTrue();
    _rig.Console.CanControl.Should().BeFalse();
  }

  [Fact]
  public async Task ApiSilent_IsNotReachable_ThenRecoversOnTheNextGoodRead()
  {
    _rig.Silent();
    await _rig.Console.StartAsync();
    _rig.Console.IsReachable.Should().BeFalse();
    _rig.Console.CanControl.Should().BeFalse();

    _rig.Source("Radio");
    await RemoteConsoleRig.Until(() =>
    {
      _rig.Time.Advance(TimeSpan.FromSeconds(3));
      return _rig.Console.CanControl;
    });

    _rig.Console.Source!.Type.Should().Be("Radio");
  }

  [Fact]
  public async Task SleepStateChanged_True_SetsIsAsleep_AndCanControlFalse()
  {
    await _rig.Console.StartAsync();
    _rig.Console.CanControl.Should().BeTrue();

    await HubEventFire.FireAsync(_rig.Hub, "SleepStateChanged", true);

    _rig.Console.IsAsleep.Should().BeTrue();
    _rig.Console.CanControl.Should().BeFalse();
  }

  [Fact]
  public async Task WhatTheConsoleAnnounces_IsTakenAsItComes()
  {
    await _rig.Console.StartAsync();
    var changes = 0;
    _rig.Console.Changed += () => changes++;

    await HubEventFire.FireAsync<VolumeDto?>(_rig.Hub, "VolumeChanged", new VolumeDto(0.55f, true));
    await HubEventFire.FireAsync<NowPlayingDto?>(_rig.Hub, "NowPlayingChanged", new NowPlayingDto { Title = "True" });

    (_rig.Console.VolumePercent, _rig.Console.IsMuted, _rig.Console.NowPlaying!.Title).Should().Be((55, true, "True"));
    changes.Should().Be(2);
  }

  /// <summary>The API announces the position twice a second while a song plays, and the phone doesn't show it.</summary>
  [Fact]
  public async Task ASongMovingOn_RedrawsNothing_ButAPauseDoes()
  {
    await _rig.Console.StartAsync();
    var changes = 0;
    _rig.Console.Changed += () => changes++;

    _rig.State(position: "00:00:01");
    await HubEventFire.FireAsync(_rig.Hub, "PlaybackStateChanged");
    changes.Should().Be(0);

    _rig.State(isPlaying: false, position: "00:00:02");
    await HubEventFire.FireAsync(_rig.Hub, "PlaybackStateChanged");
    changes.Should().Be(1);
    _rig.Console.Playback!.IsPlaying.Should().BeFalse();
  }

  [Fact]
  public async Task SecondActionWhileOneRuns_IsIgnored()
  {
    await _rig.Console.StartAsync();
    var release = new TaskCompletionSource<bool>();
    var ran = 0;
    Task<bool> Act(CancellationToken _) { ran++; return release.Task; }

    var first = _rig.Console.RunAsync(Act, "no");
    (await _rig.Console.RunAsync(Act, "no")).Should().BeFalse();
    release.SetResult(true);

    (await first).Should().BeTrue();
    ran.Should().Be(1);
    _rig.Notifications.Messages.Should().BeEmpty();
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task AFailedAction_SaysSo_AndRefreshes(bool throws)
  {
    await _rig.Console.StartAsync();
    var reads = _rig.Count(HttpMethod.Get, "/api/audio");

    var ok = await _rig.Console.RunAsync(
      _ => throws ? throw new InvalidOperationException() : Task.FromResult(false), "Couldn't skip.");

    ok.Should().BeFalse();
    _rig.Notifications.Messages.Should().ContainSingle().Which.Detail.Should().Be("Couldn't skip.");
    _rig.Count(HttpMethod.Get, "/api/audio").Should().Be(reads + 1);
    (await _rig.Console.RunAsync(_ => Task.FromResult(true), "no")).Should().BeTrue("the next action must not be blocked");
  }

  [Fact]
  public async Task AVolumeThatIsRefused_SaysSo_AndKeepsTheConsolesValue()
  {
    await _rig.Console.StartAsync();
    _rig.Api.Route(HttpMethod.Post, "/api/audio/volume/0.8", HttpStatusCode.InternalServerError, null);

    await _rig.Console.SetVolumeAsync(80);

    _rig.Console.VolumePercent.Should().Be(40);
    _rig.Notifications.Messages.Should().ContainSingle();
  }

  [Fact]
  public async Task AfterDisposal_NothingIsHeard()
  {
    await _rig.Console.StartAsync();
    await _rig.Console.DisposeAsync();

    await HubEventFire.FireAsync(_rig.Hub, "SleepStateChanged", true);

    _rig.Console.IsAsleep.Should().BeFalse();
  }
}
