namespace Radio.Core.Interfaces.Audio;

/// <summary>
/// A source that must be paused, not lowered, while an announcement plays. Spotify's terms do not allow
/// its audio to overlap other audio, so <c>AudioManager</c> silences and pauses such a source where it
/// ducks every other one.
/// </summary>
public interface IPausesForAnnouncements
{
  /// <summary>Pauses if playing, and remembers that it did. Must not throw.</summary>
  Task PauseForAnnouncementAsync();

  /// <summary>
  /// Whether it is paused only for the announcement, and will resume after it. Pausing it now, as sleep or a
  /// person does, means it stays paused.
  /// </summary>
  bool IsPausedForAnnouncement { get; }

  /// <summary>Resumes only what <see cref="PauseForAnnouncementAsync"/> paused. Must not throw.</summary>
  Task ResumeAfterAnnouncementAsync();
}
