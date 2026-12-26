namespace MZRaku.Core;

/// <summary>
/// Host keyboard input into a machine: the core's input contract, the
/// same for every front end (v1.4 design decision D2; v1.6 decision 2,
/// item 1). A front end sends four events, in the order the host raises
/// them:
///   - <see cref="OnKeyDown"/> with the key code plus the modifier flags
///     held once the key is down (e.g. <c>Control | G</c>; a Shift key's
///     own key-down carries <c>Shift</c>);
///   - <see cref="OnText"/> with the character that key typed through the
///     host's keyboard layout, if it typed one (WinForms KeyPress, SDL's
///     text-input event);
///   - <see cref="OnKeyUp"/> with the key code plus the modifiers still
///     held once it is up (a Shift key's own key-up doesn't carry
///     <c>Shift</c>);
///   - <see cref="ReleaseHeldKeys"/> when the host window loses keyboard
///     focus, because the key-ups for keys held then go elsewhere.
///
/// The machine pairs each text event with the key down waiting for one,
/// so the host layout, AltGr and dead keys decide what is typed; text
/// with no key down waiting (from an input method, say) is dropped. The
/// modifier flags are taken as given: a front end whose host reports
/// them late corrects them first (the WinForms app does, for Shift).
///
/// Front-end hotkeys (full screen, pause, menu shortcuts) are the front
/// end's business and never reach this interface, but their modifier
/// key-downs do: a Ctrl+Shift+K that opens a dialog leaves Ctrl and Shift
/// held here until <see cref="ReleaseHeldKeys"/>.
/// </summary>
public interface IKeyboardInput
{
    /// <summary>
    /// A host key went down. Returns true if the machine used it, so the
    /// front end should treat the event as handled; false when the key
    /// waits for its text, or does nothing on this machine.
    /// </summary>
    bool OnKeyDown(HostKey keyData);

    /// <summary>The character the last key down typed (its text event).</summary>
    void OnText(char ch);

    /// <summary>A host key came up. Returns true if it released a held matrix slot.</summary>
    bool OnKeyUp(HostKey keyData);

    /// <summary>
    /// Release every key the host is holding down, as if each came up.
    /// Call when the host window loses keyboard focus. Matrix bits the
    /// machine's own auto-typer set are left alone.
    /// </summary>
    void ReleaseHeldKeys();
}
