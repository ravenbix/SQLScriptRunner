using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SqlScriptRunner.App;

/// <summary>A screen whose edits show at once and take effect only on Save (US-14). It has no Avalonia types, so tests use it directly.</summary>
public interface IEditor
{
    bool HasChanges { get; }

    /// <summary>Saves the edits. False when they are not valid; the screen tells the user why.</summary>
    bool Save();

    /// <summary>Shows the last saved state again.</summary>
    void Discard();
}

/// <summary>The answer to the unsaved changes question. Cancel is the default, so closing the question window cancels.</summary>
public enum UnsavedChoice { Cancel, SaveAndContinue, DiscardChanges }

public static class Unsaved
{
    /// <summary>
    /// Asks Save and continue, Discard changes or Cancel when a screen has changes. True when the action can continue.
    /// </summary>
    public static async Task<bool> ConfirmAsync(IEnumerable<IEditor> editors, Func<Task<UnsavedChoice>> ask)
    {
        var changed = editors.Where(e => e.HasChanges).ToList();
        if (changed.Count == 0) return true;
        switch (await ask())
        {
            case UnsavedChoice.SaveAndContinue:
                return changed.All(e => e.Save()); // stops at the first edit that is not valid
            case UnsavedChoice.DiscardChanges:
                changed.ForEach(e => e.Discard());
                return true;
            default:
                return false;
        }
    }
}

/// <param name="draft">Builds the record that the screen shows now, edits included.</param>
/// <param name="save">Saves the draft and returns the saved record, or null when the draft is not valid.</param>
/// <param name="show">Fills the screen from a record; null clears it.</param>
/// <param name="same">True when two records hold the same values; default is record equality.</param>
public sealed class Editor<T>(Func<T?> draft, Func<T, T?> save, Action<T?> show, Func<T, T, bool>? same = null) : IEditor where T : class
{
    /// <summary>The last saved state; null when the screen shows no saved record.</summary>
    public T? Saved { get; private set; }

    public bool HasChanges => Saved is { } saved && draft() is { } shown && !(same ?? Equals)(shown, saved);

    public string Status => Saved is null ? "" : HasChanges ? "Unsaved changes" : "All changes saved";

    /// <summary>The record the screen shows when it has changes, else null. Pass it to <see cref="Load"/> to keep the edits.</summary>
    public T? Edits => HasChanges ? draft() : null;

    /// <summary>Makes the record the saved state and shows it, or shows the edits on top of it. Edits need a saved record.</summary>
    public void Load(T? saved, T? edits = null)
    {
        Saved = saved;
        show(saved is null ? null : edits ?? saved);
    }

    public bool Save()
    {
        if (draft() is not { } shown || save(shown) is not { } saved) return false;
        Load(saved);
        return true;
    }

    public void Discard() => show(Saved);
}

/// <summary>
/// A screen with a save bar (US-14): whether it has unsaved changes, and Save and Discard with their tooltips. The screen calls
/// <see cref="ShowSaveState"/> after each edit.
/// </summary>
public abstract partial class SaveBarScreen<T> : ObservableObject where T : class
{
    private const string NoChanges = "Unavailable: there are no unsaved changes.";

    /// <summary>The screen's editor, made in its constructor from its draft, save and show methods.</summary>
    protected abstract Editor<T> SaveBarEditor { get; }

    /// <summary>What Save does, for its tooltip.</summary>
    protected abstract string SaveAction { get; }

    /// <summary>What Discard does, for its tooltip.</summary>
    protected virtual string DiscardAction => "Return every field to its last saved value.";

    public IEditor Editor => SaveBarEditor;

    public bool IsDirty => SaveBarEditor.HasChanges;
    public string SaveStateText => SaveBarEditor.Status;
    public string SaveTip => IsDirty ? SaveAction : NoChanges;
    public string DiscardTip => IsDirty ? DiscardAction : NoChanges;

    protected void ShowSaveState()
    {
        foreach (var name in new[] { nameof(IsDirty), nameof(SaveStateText), nameof(SaveTip), nameof(DiscardTip) }) OnPropertyChanged(name);
        SaveCommand.NotifyCanExecuteChanged();
        DiscardCommand.NotifyCanExecuteChanged();
    }

    // A Save can leave every edit field as it was, so no field change reports the new save state.
    [RelayCommand(CanExecute = nameof(IsDirty))]
    private void Save()
    {
        SaveBarEditor.Save();
        ShowSaveState();
    }

    [RelayCommand(CanExecute = nameof(IsDirty))]
    private void Discard() => SaveBarEditor.Discard();
}
