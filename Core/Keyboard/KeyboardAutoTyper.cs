using System;
using System.Collections.Generic;

namespace MZRaku.Core;

/// <summary>
/// MZ-700 / MZ-800 auto-typer: drives the keyboard matrix from a queue
/// of matrix presses so the CLI --basic autorun can send "RUN\r", Load
/// BASIC source can type a program, the Font Sheet can inject a clicked
/// glyph, and any host-side scripted-input flow can play through the
/// same matrix as a live human. Split out of <see cref="Mz700Keyboard"/> in
/// v1.2 audit F-016 — the live-key handling and the auto-typer are
/// separate subsystems that happen to share the same matrix. v1.3.0
/// Phase 8.5 made it machine-neutral: the owning keyboard supplies its
/// char lookup. Both owners (the MZ-700
/// and MZ-800 keyboards; the MZ-80A has its own typer) keep SHIFT
/// at (8, 0) and CR at (0, 0).
///
/// Uses scan detection rather than fixed hold counts: after
/// asserting a press, wait for the ROM's scan-loop to observe the
/// affected row in two separate frames (its key routine reads a key
/// again to confirm it) before releasing. Falls back to a
/// <see cref="ScanTimeoutFrames"/> timeout so a masked-interrupt
/// mid-routine can't wedge the typer forever. Shifted presses are
/// staged — SHIFT (8, 0) is asserted first and we wait for row 8
/// to be scanned before dropping the key bit; without this stage
/// the OS can capture the key-down before its first scan of row 8
/// with our bit set, and permanently mis-classify the press as
/// unshifted.
///
/// The MZ-80A auto-typer is a separate implementation on
/// <see cref="Mz80aKeyboard"/> — time-based rather than
/// scan-detection (SA-1510 doesn't scan the matrix from a
/// predictable rhythm), so no shared base yet.
/// </summary>
public sealed class KeyboardAutoTyper
{
    private readonly record struct Press(int Row, int Col, bool MzShift);

    private readonly KeyboardMatrixBase _kb;
    private readonly Func<char, (int Row, int Col, bool MzShift)?> _lookup;
    private readonly Queue<Press> _typeQueue = new();
    private Press? _current;

    private enum AutoPhase
    {
        Idle,
        AwaitShiftScan,   // shifted keys only — wait for OS to see shift
        AwaitKeyScan,     // wait for OS to see the key (with shift if any)
        AwaitKeyConfirm,  // ...and see it again in a later frame (debounce)
        AwaitRelease,     // wait for OS to see key-up
        EnterCooldown     // BASIC line-parse delay after Enter
    }
    private AutoPhase _phase;
    private int _phaseFramesLeft;

    // Safety net: if the OS isn't scanning the keyboard (e.g.
    // interrupts masked, mid-routine), don't wait forever. ~10 host
    // frames (~167ms) is well under the old 12-frame fixed hold but
    // generous enough to cover any realistic gap between scan bursts.
    private const int ScanTimeoutFrames = 10;

    // After Enter, BASIC tokenises and inserts the line; the
    // scan-loop pauses during that work. Hold this fixed cooldown
    // to give BASIC headroom before the next press lands. Empirical,
    // same as before.
    private const int EnterCooldownFrames = 30;

    /// <param name="kb">The keyboard whose matrix is driven.</param>
    /// <param name="lookup">The machine's char map (null = not typeable).</param>
    internal KeyboardAutoTyper(
        KeyboardMatrixBase kb,
        Func<char, (int Row, int Col, bool MzShift)?> lookup)
    {
        _kb = kb;
        _lookup = lookup;
    }

    /// <summary>True when nothing is queued or in progress.</summary>
    public bool Idle => _phase == AutoPhase.Idle && _typeQueue.Count == 0;

    /// <summary>
    /// Queue a string, one char-map press per character ('\r' or '\n'
    /// presses CR). Characters the char map doesn't have are skipped.
    /// </summary>
    public void TypeString(string s)
    {
        foreach (char ch in s) TypeChar(ch);
    }

    internal void TypeChar(char ch)
    {
        // CR/LF aren't in the char maps (Enter is a special key); translate here.
        if (ch == '\r' || ch == '\n')
        {
            _typeQueue.Enqueue(new Press(0, 0, false));
            return;
        }
        if (_lookup(ch) is { } p) _typeQueue.Enqueue(new Press(p.Row, p.Col, p.MzShift));
    }

    /// <summary>
    /// Queue a raw matrix-position press for the auto-typer. Used
    /// to drive the keyboard from sources that don't go through a
    /// Unicode char — e.g. the Font Sheet's click-to-input flow,
    /// which knows the MZ display code but not necessarily its
    /// host-keyboard glyph.
    /// </summary>
    public void TypePress(Mz700CharMap.Press p) => _typeQueue.Enqueue(new Press(p.Row, p.Col, p.MzShift));

    internal void Tick()
    {
        switch (_phase)
        {
            case AutoPhase.Idle:
            {
                if (_typeQueue.Count == 0) return;
                var p = _typeQueue.Dequeue();
                _current = p;
                // Set shift to the press's required state in both
                // cases — false explicitly clears any stale state left
                // by a prior shifted press.
                _kb.SetMatrix(8, 0, p.MzShift);
                _kb.ClearScanObservation();
                if (p.MzShift)
                {
                    // Stage shift first; key follows once OS has scanned row 8.
                    _phase = AutoPhase.AwaitShiftScan;
                }
                else
                {
                    _kb.SetMatrix(p.Row, p.Col, true);
                    _phase = AutoPhase.AwaitKeyScan;
                }
                _phaseFramesLeft = ScanTimeoutFrames;
                break;
            }

            case AutoPhase.AwaitShiftScan:
            {
                bool observed = _kb.WasStrobeScanned(8);
                if (observed || --_phaseFramesLeft <= 0)
                {
                    var pa = _current!.Value;
                    _kb.SetMatrix(pa.Row, pa.Col, true);
                    _kb.ClearScanObservation();
                    _phase = AutoPhase.AwaitKeyScan;
                    _phaseFramesLeft = ScanTimeoutFrames;
                }
                break;
            }

            case AutoPhase.AwaitKeyScan:
            {
                var pa = _current!.Value;
                if (_kb.WasStrobeScanned(pa.Row))
                {
                    // Seen once. The ROM's key routine reads the row
                    // again to confirm the key is still down, so keep
                    // it down until a later frame has scanned it too:
                    // a press seen by a single read just before the
                    // frame ended was released before the confirming
                    // read, and dropped (Dragon Caves' auto-RUN typed
                    // "UN" once Z80Core 8352b4c gave LD r,(HL) its
                    // real 7 T-states).
                    _kb.ClearScanObservation();
                    _phase = AutoPhase.AwaitKeyConfirm;
                    _phaseFramesLeft = ScanTimeoutFrames;
                }
                else if (--_phaseFramesLeft <= 0)
                {
                    ReleaseCurrent(pa);
                }
                break;
            }

            case AutoPhase.AwaitKeyConfirm:
            {
                var pa = _current!.Value;
                if (_kb.WasStrobeScanned(pa.Row) || --_phaseFramesLeft <= 0)
                    ReleaseCurrent(pa);
                break;
            }

            case AutoPhase.AwaitRelease:
            {
                var pa = _current!.Value;
                bool observed = _kb.WasStrobeScanned(pa.Row);
                if (observed || --_phaseFramesLeft <= 0)
                {
                    if (pa.Row == 0 && pa.Col == 0)
                    {
                        _phase = AutoPhase.EnterCooldown;
                        _phaseFramesLeft = EnterCooldownFrames;
                    }
                    else
                    {
                        _current = null;
                        _phase = AutoPhase.Idle;
                    }
                }
                break;
            }

            case AutoPhase.EnterCooldown:
                if (--_phaseFramesLeft <= 0)
                {
                    _current = null;
                    _phase = AutoPhase.Idle;
                }
                break;
        }
    }

    // Release the key and (any) shift together, then wait for the ROM
    // to see the key-up.
    private void ReleaseCurrent(Press pa)
    {
        _kb.SetMatrix(pa.Row, pa.Col, false);
        if (pa.MzShift)
            _kb.SetMatrix(8, 0, false);
        _kb.ClearScanObservation();
        _phase = AutoPhase.AwaitRelease;
        _phaseFramesLeft = ScanTimeoutFrames;
    }
}
