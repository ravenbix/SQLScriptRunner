using SqlScriptRunner.Core;

namespace SqlScriptRunner.App.Tests;

/// <summary>US-14: edits show at once and take effect only on Save; Discard returns to the last saved state. Plain C#, without Avalonia.</summary>
public sealed class UnsavedTests
{
    /// <summary>A screen whose form holds one Settings record. Save stores it unless Valid is false.</summary>
    private sealed class Screen
    {
        public Settings? Form;
        public bool Valid = true;
        public List<Settings> Stored = [];
        public Editor<Settings> Editor { get; }

        public Screen() => Editor = new(() => Form, Save, s => Form = s);

        private Settings? Save(Settings draft)
        {
            if (!Valid) return null;
            Stored.Add(draft);
            return draft;
        }
    }

    [Fact]
    public void A_loaded_screen_has_no_changes()
    {
        var screen = new Screen();
        screen.Editor.Load(new Settings(8));

        Assert.Equal(new Settings(8), screen.Form);
        Assert.False(screen.Editor.HasChanges);
        Assert.Equal("All changes saved", screen.Editor.Status);
    }

    [Fact]
    public void An_edit_shows_unsaved_changes_until_it_is_undone()
    {
        var screen = new Screen();
        screen.Editor.Load(new Settings(8));

        screen.Form = new Settings(2);
        Assert.True(screen.Editor.HasChanges);
        Assert.Equal("Unsaved changes", screen.Editor.Status);

        screen.Form = new Settings(8);
        Assert.False(screen.Editor.HasChanges);
    }

    [Fact]
    public void Save_stores_the_edits_and_makes_them_the_saved_state()
    {
        var screen = new Screen();
        screen.Editor.Load(new Settings(8));
        screen.Form = new Settings(2);

        Assert.True(screen.Editor.Save());

        Assert.Equal([new Settings(2)], screen.Stored);
        Assert.Equal(new Settings(2), screen.Editor.Saved);
        Assert.False(screen.Editor.HasChanges);
    }

    [Fact]
    public void Save_that_is_not_valid_keeps_the_edits()
    {
        var screen = new Screen { Valid = false };
        screen.Editor.Load(new Settings(8));
        screen.Form = new Settings(2);

        Assert.False(screen.Editor.Save());

        Assert.Equal(new Settings(2), screen.Form);
        Assert.True(screen.Editor.HasChanges);
    }

    [Fact]
    public void Discard_returns_to_the_last_saved_state()
    {
        var screen = new Screen();
        screen.Editor.Load(new Settings(8));
        screen.Form = new Settings(2, StopOnFailure: false);

        screen.Editor.Discard();

        Assert.Equal(new Settings(8), screen.Form);
        Assert.Empty(screen.Stored);
        Assert.False(screen.Editor.HasChanges);
    }

    [Fact]
    public void Reloading_the_saved_state_can_keep_the_edits_on_screen()
    {
        var screen = new Screen();
        screen.Editor.Load(new Settings(8));
        screen.Form = new Settings(2);

        screen.Editor.Load(new Settings(6), screen.Editor.Edits);

        Assert.Equal(new Settings(2), screen.Form);
        Assert.Equal(new Settings(6), screen.Editor.Saved);
        Assert.True(screen.Editor.HasChanges);
    }

    [Fact]
    public void Edits_are_dropped_when_the_saved_record_is_gone()
    {
        var screen = new Screen();
        screen.Editor.Load(new Settings(8));
        screen.Form = new Settings(2);

        screen.Editor.Load(null, screen.Editor.Edits);

        Assert.Null(screen.Form);
        Assert.False(screen.Editor.HasChanges);
    }

    private static (Screen Edited, Screen Clean) TwoScreens()
    {
        var (edited, clean) = (new Screen(), new Screen());
        edited.Editor.Load(new Settings(8));
        clean.Editor.Load(new Settings(8));
        edited.Form = new Settings(2);
        return (edited, clean);
    }

    [Fact]
    public async Task Continuing_with_no_changes_does_not_ask()
    {
        var screen = new Screen();
        screen.Editor.Load(new Settings(8));
        var asked = false;

        Assert.True(await Unsaved.ConfirmAsync([screen.Editor], () =>
        {
            asked = true;
            return Task.FromResult(UnsavedChoice.Cancel);
        }));
        Assert.False(asked);
    }

    [Fact]
    public async Task Save_and_continue_saves_the_changed_screens()
    {
        var (edited, clean) = TwoScreens();

        Assert.True(await Unsaved.ConfirmAsync([edited.Editor, clean.Editor], () => Task.FromResult(UnsavedChoice.SaveAndContinue)));

        Assert.Equal([new Settings(2)], edited.Stored);
        Assert.Empty(clean.Stored);
        Assert.False(edited.Editor.HasChanges);
    }

    [Fact]
    public async Task Save_and_continue_does_not_continue_when_a_save_is_not_valid()
    {
        var (edited, _) = TwoScreens();
        edited.Valid = false;

        Assert.False(await Unsaved.ConfirmAsync([edited.Editor], () => Task.FromResult(UnsavedChoice.SaveAndContinue)));

        Assert.True(edited.Editor.HasChanges);
    }

    [Fact]
    public async Task Discard_changes_continues_with_the_saved_state()
    {
        var (edited, clean) = TwoScreens();

        Assert.True(await Unsaved.ConfirmAsync([edited.Editor, clean.Editor], () => Task.FromResult(UnsavedChoice.DiscardChanges)));

        Assert.Equal(new Settings(8), edited.Form);
        Assert.Empty(edited.Stored);
    }

    [Fact]
    public async Task Cancel_keeps_the_edits_and_does_not_continue()
    {
        var (edited, _) = TwoScreens();

        Assert.False(await Unsaved.ConfirmAsync([edited.Editor], () => Task.FromResult(UnsavedChoice.Cancel)));

        Assert.Equal(new Settings(2), edited.Form);
        Assert.Empty(edited.Stored);
    }

    [Fact]
    public void Closing_the_question_window_means_cancel() => Assert.Equal(UnsavedChoice.Cancel, default(UnsavedChoice));

    [Fact]
    public void A_screen_with_no_record_has_no_status()
    {
        var screen = new Screen { Form = new Settings(2) };

        Assert.False(screen.Editor.HasChanges);
        Assert.Equal("", screen.Editor.Status);
    }
}
