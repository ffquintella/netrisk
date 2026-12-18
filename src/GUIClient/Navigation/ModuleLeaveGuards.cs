using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GUIClient.Models;

namespace GUIClient.Navigation;

/// <summary>A shell module that can hold unsaved changes, and asks before they are discarded (S61 §6.2).</summary>
public interface IModuleLeaveGuard
{
    bool HasUnsavedChanges { get; }

    /// <summary>Asks whether to discard the changes; true — and the changes discarded — when the user agrees.</summary>
    Task<bool> ConfirmLeaveAsync();
}

/// <summary>
/// The modules the shell asks before switching away from them or closing (T455, S61 §6.2): the customise mode of the
/// main dashboard today. Each registers itself, as with <see cref="SelectableModules"/>; weak references, so a discarded
/// module is not kept alive. A module with nothing unsaved is never asked.
/// </summary>
public sealed class ModuleLeaveGuards
{
    private readonly Dictionary<AvaliableViews, WeakReference<IModuleLeaveGuard>> _guards = new();
    private readonly object _lock = new();

    public void Register(AvaliableViews view, IModuleLeaveGuard guard)
    {
        ArgumentNullException.ThrowIfNull(guard);
        lock (_lock) _guards[view] = new WeakReference<IModuleLeaveGuard>(guard);
    }

    /// <summary>Forgets <paramref name="guard"/>; another guard registered since for the view stays.</summary>
    public void Unregister(AvaliableViews view, IModuleLeaveGuard guard)
    {
        lock (_lock)
            if (_guards.TryGetValue(view, out var reference) && reference.TryGetTarget(out var current) && ReferenceEquals(current, guard))
                _guards.Remove(view);
    }

    public IModuleLeaveGuard? Find(AvaliableViews view)
    {
        lock (_lock)
            return _guards.TryGetValue(view, out var reference) && reference.TryGetTarget(out var guard) ? guard : null;
    }

    public bool HasUnsavedChanges => Live().Any(g => g.HasUnsavedChanges);

    /// <summary>Switching from <paramref name="from"/> to <paramref name="to"/>: whether the shell may go on.</summary>
    public Task<bool> CanLeaveAsync(AvaliableViews from, AvaliableViews to) =>
        from == to || Find(from) is not { HasUnsavedChanges: true } guard
            ? Task.FromResult(true)
            : guard.ConfirmLeaveAsync();

    /// <summary>Closing the application: every module with unsaved changes asks; the first "no" keeps it open.</summary>
    public async Task<bool> CanCloseAsync()
    {
        foreach (var guard in Live().Where(g => g.HasUnsavedChanges))
            if (!await guard.ConfirmLeaveAsync())
                return false;
        return true;
    }

    private List<IModuleLeaveGuard> Live()
    {
        lock (_lock)
            return _guards.Values.Select(r => r.TryGetTarget(out var g) ? g : null).OfType<IModuleLeaveGuard>().ToList();
    }
}
