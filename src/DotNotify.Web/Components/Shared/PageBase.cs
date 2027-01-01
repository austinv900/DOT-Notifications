using DotNotify.Core;
using DotNotify.Core.Admin;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using MudBlazor;

namespace DotNotify.Web.Components.Shared;

/// <summary>Shared by pages that act for the signed-in person.</summary>
public abstract class PageBase : ComponentBase, IDisposable
{
    readonly CancellationTokenSource _gone = new();
    [CascadingParameter] Task<AuthenticationState>? AuthState { get; set; }
    [Inject] protected ISnackbar Snackbar { get; set; } = null!;
    [Inject] ILogger<PageBase> Log { get; set; } = null!;

    /// <summary>Cancelled when the person leaves the page.</summary>
    protected CancellationToken Gone { get; }
    protected PageBase() => Gone = _gone.Token;
    protected Actor Me { get; private set; } = new(0, "");
    protected bool Busy { get; private set; }

    protected override async Task OnInitializedAsync()
    {
        if (AuthState is not null && (await AuthState).User.ToActor() is { } actor) Me = actor;
    }

    /// <summary>Runs an action, and shows its problem or the given message. Returns false if it failed.</summary>
    protected async Task<bool> TryAsync(Func<Task> action, string? done = null)
    {
        if (Busy) return false;
        Busy = true;
        try
        {
            await action();
            if (done is not null) Snackbar.Add(done, Severity.Success);
            return true;
        }
        catch (UserErrorException e) { Snackbar.Add(e.Message, Severity.Error); }
        catch (OperationCanceledException) when (Gone.IsCancellationRequested) { }
        catch (Exception e)
        {
            Log.LogError(e, "A dashboard action failed");
            Snackbar.Add("That didn't work. Try again in a moment.", Severity.Error);
        }
        finally { Busy = false; }
        return false;
    }

    public virtual void Dispose()
    {
        _gone.Cancel();
        _gone.Dispose();
        GC.SuppressFinalize(this);
    }
}
