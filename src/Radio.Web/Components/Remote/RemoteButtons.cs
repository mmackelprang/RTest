using Microsoft.AspNetCore.Components;
using Radio.Web.Services.Remote;

namespace Radio.Web.Components.Remote;

/// <summary>
/// A row of buttons that act on the console. It follows the console itself: a component whose parameters haven't
/// changed is not drawn again with its parent, so the buttons would go on showing how things were.
/// </summary>
public abstract class RemoteButtons : ComponentBase, IDisposable
{
  [Inject] protected RemoteConsole Console { get; set; } = default!;

  /// <summary>Whether a tap would do nothing now.</summary>
  protected bool Off => !Console.CanControl || Console.IsBusy;

  protected override void OnInitialized() => Console.Changed += OnConsoleChanged;

  private void OnConsoleChanged() => _ = InvokeAsync(StateHasChanged);

  public void Dispose()
  {
    Console.Changed -= OnConsoleChanged;
    GC.SuppressFinalize(this);
  }
}
