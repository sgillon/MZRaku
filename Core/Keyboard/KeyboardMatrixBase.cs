using System.Collections.Generic;

namespace MZRaku.Core;

/// <summary>
/// Shared plumbing for the three Sharp keyboards
/// (<see cref="Mz700Keyboard"/>, <see cref="Mz800Keyboard"/> and
/// <see cref="Mz80aKeyboard"/>): the
/// 10 × 8 active-low matrix backing, the input contract
/// (<see cref="IKeyboardInput"/>), the hold bookkeeping, the shift-race
/// stage buffer, the "any-hold gates PC shift" effective-shift rule. All three machines' 8255 PPI
/// wiring is identical at this layer (strobe 0-9 → Port A, column
/// bits back on Port B, pressed = 0), so the primitives are shared
/// verbatim.
///
/// v1.2 audit F-015 / F-021 extracted this. Concrete keyboards keep
/// only the per-machine behaviour: the MZ-700 and MZ-800 drive a
/// scan-detection auto-typer; MZ-80A holds
/// InvertLetterShift / different special-key map shape /
/// time-based auto-typer / Ctrl-key routing.
///
/// The base implements <see cref="IKeyboardInput"/> itself, the same
/// for every machine and every front end (v1.6 Phase 1.3): it records
/// PC Shift from the flags each event carries, and pairs a text event
/// with the key down waiting for it. Each machine supplies
/// <see cref="KeyDown"/>, <see cref="Character"/> and
/// <see cref="KeyUp"/>, which still hold its own layering.
///
/// The shift-slot coordinate is exposed via <see cref="ShiftSlot"/>
/// — MZ-700 and MZ-800 SHIFT sit at (8, 0), MZ-80A at (0, 0). The
/// matrix bit is the only place SHIFT goes: every ROM reads it from
/// there. (The MZ-700 and MZ-800 also copied it into $1170 until
/// v1.5 4.11a; that byte is the 1Z-013A monitor's GRAPH flag, so
/// SHIFT typed GRAPH glyphs at the monitor prompt: B15.)
/// </summary>
public abstract class KeyboardMatrixBase : IKeyboardMatrix, IKeyboardInput
{
    // Matrix backing: bit N of _rows[strobe] is column N of that
    // strobe. Active-low, so 0 = pressed. Public ReadRow / SetMatrix
    // are the only supported ways to touch this array from outside.
    protected readonly byte[] _rows = new byte[10];

    /// <summary>
    /// One held key: the matrix bits its KeyDown asserted plus its
    /// shift-state requirement. ExplicitMzShift:
    ///   true  → hold requires MZ shift bit SET while held
    ///   false → hold requires MZ shift bit CLEAR while held
    ///   null  → no preference, pass through PC shift state
    /// Both true and false are "overrides" — without the false
    /// override, an unshifted char produced via PC Shift (e.g. UK
    /// Shift+' → '@') gets clobbered the next time
    /// <see cref="ApplyShiftState"/> fires with PC Shift held.
    /// </summary>
    protected record ActiveHold(int Row, int Col, bool? ExplicitMzShift);

    /// <summary>Live holds keyed by the originating PC virtual key.</summary>
    protected readonly Dictionary<HostKey, ActiveHold> _holds = new();

    /// <summary>
    /// The key down waiting for its text event (<see cref="AwaitText"/>),
    /// or None.
    /// </summary>
    private HostKey _pendingDownVk = HostKey.None;

    /// <summary>
    /// PC Shift as the latest key event's flags gave it (see
    /// <see cref="IKeyboardInput"/>: the front end has corrected them).
    /// </summary>
    protected bool _pcShift;

    /// <summary>
    /// A press whose key bit is being held back until a ROM scan
    /// observes the shift state. See
    /// <see cref="LiveShiftStageFrames"/> and
    /// <see cref="TickStagedKeyBits"/>.
    /// </summary>
    protected record struct StagedPress(HostKey Vk, int Row, int Col, int FramesLeft);
    protected readonly List<StagedPress> _stagedKeyBits = new();

    /// <summary>
    /// Two frames empirically clears the unshifted-`'` race on
    /// typical hardware; smaller values still leak presses where
    /// the ROM's GETKY happened to enter its scan loop just before
    /// the shift state updated.
    /// </summary>
    protected const int LiveShiftStageFrames = 2;

    /// <summary>Bit N = 1 means the OS scanned row N since the auto-typer last cleared the mask.</summary>
    private int _scanMask;

    public KeyboardDiagnostics Diag { get; } = new();

    protected KeyboardMatrixBase()
    {
        for (int i = 0; i < 10; i++) _rows[i] = 0xFF;
    }

    /// <summary>
    /// Matrix coordinates of MZ SHIFT on this machine. MZ-700 is
    /// (8, 0); MZ-80A is (0, 0). Used by
    /// <see cref="ApplyShiftState"/> so the base doesn't have to
    /// know which machine it's serving.
    /// </summary>
    protected abstract (int Row, int Col) ShiftSlot { get; }

    public virtual byte ReadRow(int strobe)
    {
        if (strobe < 0 || strobe > 9) return 0xFF;
        _scanMask |= 1 << strobe;
        Diag.LastScanRow = strobe;
        return _rows[strobe];
    }

    /// <summary>
    /// Side-effect-free row read for diagnostic UIs — does not
    /// touch the auto-typer's scan mask or the diagnostic's
    /// last-scanned-row.
    /// </summary>
    public byte PeekMatrixRow(int row) =>
        (row < 0 || row > 9) ? (byte)0xFF : _rows[row];

    internal void SetMatrix(int row, int col, bool pressed)
    {
        if (row < 0 || row > 9 || col < 0 || col > 7) return;
        byte mask = (byte)(1 << col);
        if (pressed) _rows[row] &= (byte)~mask;
        else _rows[row] |= mask;
    }

    /// <summary>
    /// Release every held bit, clear holds + staged presses + the
    /// pending KeyDown. Machine subclasses can override to reset any
    /// additional per-machine state.
    /// </summary>
    public virtual void ReleaseAll()
    {
        for (int i = 0; i < 10; i++) _rows[i] = 0xFF;
        _holds.Clear();
        _pendingDownVk = HostKey.None;
        _stagedKeyBits.Clear();
    }

    /// <summary>
    /// The host window lost focus (<see cref="IKeyboardInput.ReleaseHeldKeys"/>):
    /// release each host hold's matrix bit, drop staged presses and the
    /// pending KeyDown, forget PC shift, and recompute the shift bit.
    /// Unlike <see cref="ReleaseAll"/> it leaves other matrix bits (the
    /// auto-typer's) alone, and does nothing when no host key is down.
    /// Without it a hotkey such as Ctrl+Shift+K, whose key-ups go to the
    /// dialog it opens, left MZ CTRL and SHIFT held until a reset.
    /// </summary>
    public virtual void ReleaseHeldKeys()
    {
        if (_holds.Count == 0 && _stagedKeyBits.Count == 0 &&
            _pendingDownVk == HostKey.None && !_pcShift)
            return;
        foreach (var h in _holds.Values)
            SetMatrix(h.Row, h.Col, false);
        _holds.Clear();
        _stagedKeyBits.Clear();
        _pendingDownVk = HostKey.None;
        _pcShift = false;
        ApplyShiftState();
    }

    /// <summary>
    /// Write the current <see cref="EffectiveMzShift"/> value to
    /// the shift matrix bit.
    /// </summary>
    protected void ApplyShiftState()
    {
        var slot = ShiftSlot;
        SetMatrix(slot.Row, slot.Col, EffectiveMzShift());
    }

    /// <summary>
    /// Resolve the MZ shift bit's desired state.
    /// - Any active hold with an explicit MzShift requirement wins
    ///   (e.g. UK Shift+' → '@' wants shift OFF even though PC
    ///   Shift is held).
    /// - Otherwise, if at least one hold is active, fall through
    ///   to PC shift state (lets Shift+arrow assert MZ shift on
    ///   the arrow's SpecialKey hold).
    /// - With no holds at all, returns false unconditionally. PC
    ///   Shift held alone does NOT raise the MZ shift bit: the MZ
    ///   only cares about shift state when a key is also being
    ///   pressed, and asserting it between presses opens a window
    ///   where the ROM's GETKY can cache "shift held" and apply it
    ///   to the next press even when that press's MzShift
    ///   requirement disagrees.
    /// </summary>
    protected bool EffectiveMzShift()
    {
        bool anyHold = false;
        foreach (var h in _holds.Values)
        {
            if (h.ExplicitMzShift.HasValue) return h.ExplicitMzShift.Value;
            anyHold = true;
        }
        return anyHold && _pcShift;
    }

    /// <summary>
    /// Asserts a special or override key's matrix bit, after
    /// <see cref="ApplyShiftState"/> has set SHIFT. When SHIFT is on, the
    /// bit is staged a couple of frames behind it, as shifted character
    /// presses are: BASIC can read SHIFT just before both bits land in
    /// the same instant, and then takes the key as unshifted. Live
    /// Shift+F12 (SHIFT+ALPHA) missed about one press in three that way
    /// on the MZ-700 (v1.5 4.8a), and the <c>mz800_keys</c> case missed
    /// two in ten on the MZ-800 (4.11a). The MZ-80A doesn't use it: its
    /// cases show no miss.
    /// </summary>
    protected void PressKeyBit(HostKey vk, int row, int col)
    {
        if (EffectiveMzShift())
            _stagedKeyBits.Add(new StagedPress(vk, row, col, LiveShiftStageFrames));
        else
            SetMatrix(row, col, true);
    }

    protected static bool IsShiftKey(HostKey k) =>
        k == HostKey.ShiftKey || k == HostKey.LShiftKey || k == HostKey.RShiftKey;

    // ---- The input contract (IKeyboardInput) ---------------------------

    /// <inheritdoc/>
    public bool OnKeyDown(HostKey keyData)
    {
        _pcShift = (keyData & HostKey.Shift) != 0;
        return KeyDown(keyData);
    }

    /// <inheritdoc/>
    public void OnText(char ch)
    {
        Diag.LastKeyChar = ch;
        if (_pendingDownVk == HostKey.None) return;
        var vk = _pendingDownVk;
        _pendingDownVk = HostKey.None;
        Character(vk, ch);
    }

    /// <inheritdoc/>
    public bool OnKeyUp(HostKey keyData)
    {
        _pcShift = (keyData & HostKey.Shift) != 0;
        if (_pendingDownVk == (keyData & HostKey.KeyCode)) _pendingDownVk = HostKey.None;
        return KeyUp(keyData);
    }

    /// <summary>
    /// The machine's key-down: the override and special-key layers. A key
    /// left to the char map calls <see cref="AwaitText"/> and returns
    /// false. PC Shift (<see cref="_pcShift"/>) is already set.
    /// </summary>
    protected abstract bool KeyDown(HostKey keyData);

    /// <summary>
    /// The character <paramref name="vk"/> typed: the char-map layer.
    /// </summary>
    protected abstract void Character(HostKey vk, char ch);

    /// <summary>
    /// The machine's key-up: release the key's hold and recompute SHIFT.
    /// PC Shift (<see cref="_pcShift"/>) is already set, and the key no
    /// longer waits for text.
    /// </summary>
    protected abstract bool KeyUp(HostKey keyData);

    /// <summary>
    /// Leave <paramref name="vk"/> waiting for its text event, which
    /// <see cref="OnText"/> passes to <see cref="Character"/>.
    /// </summary>
    protected void AwaitText(HostKey vk) => _pendingDownVk = vk;

    /// <summary>
    /// Per-frame progression of staged shifted-key presses.
    /// Decrements each entry's countdown; when it hits zero the
    /// key bit lands (if the hold's still live). Skips presses
    /// whose hold has already been released — a press that arrives
    /// and releases inside the stage window simply doesn't
    /// register, which is preferable to mis-translating it.
    /// </summary>
    internal void TickStagedKeyBits()
    {
        if (_stagedKeyBits.Count == 0) return;
        for (int i = _stagedKeyBits.Count - 1; i >= 0; i--)
        {
            var s = _stagedKeyBits[i];
            int left = s.FramesLeft - 1;
            if (left > 0)
            {
                _stagedKeyBits[i] = s with { FramesLeft = left };
                continue;
            }
            if (_holds.ContainsKey(s.Vk))
                SetMatrix(s.Row, s.Col, true);
            _stagedKeyBits.RemoveAt(i);
        }
    }

    // Thin scan-observation accessors used by the auto-typer to detect
    // whether the ROM's scan loop has actually read the row a press was
    // asserted on, and by the MZ-800 source-typing gate to see BASIC's
    // full key-wait scan. Internal so external callers can't peek at raw
    // scan state.
    internal bool WasStrobeScanned(int strobe) => (_scanMask & (1 << strobe)) != 0;
    internal bool AllStrobesScanned => (_scanMask & 0x3FF) == 0x3FF;
    internal void ClearScanObservation() => _scanMask = 0;
}
