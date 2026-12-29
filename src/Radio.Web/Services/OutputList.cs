using Radio.Web.Models;
using Radio.Web.Services.ApiClients;

namespace Radio.Web.Services;

/// <summary>The outputs to offer: without the ones the owner has hidden, and by the names the owner gave them.</summary>
public static class OutputList
{
  /// <returns>The outputs, or null when they could not be read.</returns>
  public static async Task<List<AudioDeviceDto>?> LoadAsync(DevicesApiService devices, CancellationToken cancellationToken = default)
  {
    var outputsTask = devices.GetOutputDevicesAsync(cancellationToken);
    var displayTask = devices.GetDeviceDisplaySettingsAsync(cancellationToken);
    await Task.WhenAll(outputsTask, displayTask);

    var outputs = await outputsTask;
    var displaySettings = await displayTask;
    if (outputs is null || displaySettings is null)
    {
      return outputs;
    }

    var hiddenNames = displaySettings
      .Where(d => d.IsHidden)
      .Select(d => d.RawName)
      .ToHashSet(StringComparer.OrdinalIgnoreCase);
    outputs = outputs.Where(o => !hiddenNames.Contains(o.Name)).ToList();

    foreach (var output in outputs)
    {
      var display = displaySettings.FirstOrDefault(d => d.RawName.Equals(output.Name, StringComparison.OrdinalIgnoreCase));
      if (display?.FriendlyNameOverride != null)
      {
        output.Name = display.FriendlyNameOverride;
      }
    }

    return outputs;
  }
}
