using M = MZRaku.Core.MachineType;

namespace MZRaku.Core.Tests;

/// <summary>
/// Host key events in, matrix cells out, on all three machines. Written
/// against v1.5.1's behaviour before the v1.6 keyboard rework; a test
/// named "Today_" pins something that rework means to change
/// (docs/v1.6-plan.md, decision 2). Expected cells are written out here,
/// not read from the core's tables, so a table slip shows.
/// </summary>
public class KeyboardTests
{
    private const HostKey Shift = HostKey.Shift, Ctrl = HostKey.Control;

    /// <summary>The SHIFT cell: strobe 8 bit 0, or strobe 0 bit 0 on the MZ-80A.</summary>
    private static string ShiftCell(MachineType m) => m == M.MZ80A ? "0,0" : "8,0";

    /// <summary>The cells for a key with SHIFT, in scan order.</summary>
    private static string WithShift(MachineType m, string cell) =>
        string.Join(" ", new[] { ShiftCell(m), cell }.OrderBy(s => s, StringComparer.Ordinal));

    private static string Overrides(MachineType m, string line) => $"[KeyOverrides.{m}]\n{line}\n";
    private static string CharOverrides(MachineType m, string line) =>
        (m == M.MZ700 ? "[CharMap]" : $"[CharMap.{m}]") + $"\n{line}\n";

    // --- characters ---

    [Theory]
    [InlineData(M.MZ700), InlineData(M.MZ80A), InlineData(M.MZ800)]
    public void NothingPressedReadsNothing(MachineType m)
    {
        var rig = new KeyboardRig(m);
        Assert.Equal("", rig.Scan());
        Assert.Equal(0xFF, rig.ReadStrobe(10));
        rig.Frames(3);
        Assert.Equal("", rig.Scan());
    }

    [Theory]
    // Both cases type the capital on the MZ-700 and MZ-800.
    [InlineData(M.MZ700, 'a', "4,7"), InlineData(M.MZ700, 'A', "4,7")]
    [InlineData(M.MZ800, 'a', "4,7"), InlineData(M.MZ800, 'A', "4,7")]
    [InlineData(M.MZ700, 'e', "4,3"), InlineData(M.MZ800, 'e', "4,3")]
    [InlineData(M.MZ700, '1', "5,7"), InlineData(M.MZ800, '1', "5,7")]
    [InlineData(M.MZ700, ' ', "6,4"), InlineData(M.MZ800, ' ', "6,4"), InlineData(M.MZ80A, ' ', "4,0")]
    [InlineData(M.MZ700, '/', "7,0"), InlineData(M.MZ800, '/', "7,0"), InlineData(M.MZ80A, '/', "6,1")]
    [InlineData(M.MZ700, '?', "7,1"), InlineData(M.MZ800, '?', "7,1"), InlineData(M.MZ80A, '?', "7,0")]
    [InlineData(M.MZ80A, ';', "6,2"), InlineData(M.MZ80A, '\\', "7,6")]
    public void PlainCharacterPressesItsCellAtOnce(MachineType m, char c, string cell)
    {
        var rig = new KeyboardRig(m);
        Assert.False(rig.Down(HostKey.A, c));   // left for the character
        Assert.Equal(cell, rig.Scan());
        rig.Up(HostKey.A);
        Assert.Equal("", rig.Scan());
    }

    [Theory]
    [InlineData(M.MZ700, '\'', "5,1"), InlineData(M.MZ800, '\'', "5,1"), InlineData(M.MZ80A, '\'', "6,4")]
    [InlineData(M.MZ700, '!', "5,7"), InlineData(M.MZ800, '!', "5,7")]
    [InlineData(M.MZ700, '£', "5,5"), InlineData(M.MZ800, '£', "5,5"), InlineData(M.MZ80A, '£', "2,6")]
    [InlineData(M.MZ700, '=', "6,5"), InlineData(M.MZ800, '=', "6,5"), InlineData(M.MZ80A, '=', "6,6")]
    [InlineData(M.MZ80A, '|', "7,6")]
    public void ShiftedCharacterPutsShiftDownTwoFramesAhead(MachineType m, char c, string cell)
    {
        var rig = new KeyboardRig(m);
        rig.Down(HostKey.Oem7, c);
        Assert.Equal(ShiftCell(m), rig.Scan());
        rig.Frames(1);
        Assert.Equal(ShiftCell(m), rig.Scan());
        rig.Frames(1);
        Assert.Equal(WithShift(m, cell), rig.Scan());
        rig.Up(HostKey.Oem7);
        Assert.Equal("", rig.Scan());
    }

    [Theory]
    [InlineData(M.MZ700), InlineData(M.MZ80A), InlineData(M.MZ800)]
    public void ShiftedKeyReleasedWhileWaitingNeverLands(MachineType m)
    {
        var rig = new KeyboardRig(m);
        rig.Down(HostKey.Oem7, '\'');
        rig.Frames(1);
        rig.Up(HostKey.Oem7);
        Assert.Equal("", rig.Scan());
        rig.Frames(5);
        Assert.Equal("", rig.Scan());
    }

    [Theory]
    [InlineData(M.MZ700), InlineData(M.MZ80A), InlineData(M.MZ800)]
    public void ShiftedKeyTappedAgainWaitsItsFullTwoFrames(MachineType m)
    {
        var rig = new KeyboardRig(m);
        rig.Down(HostKey.Oem7, '\'');
        rig.Frames(1);
        rig.Up(HostKey.Oem7);
        rig.Down(HostKey.Oem7, '\'');
        rig.Frames(1);                       // the first tap's wait is gone
        Assert.Equal(ShiftCell(m), rig.Scan());
    }

    [Theory]
    [InlineData(M.MZ700), InlineData(M.MZ80A), InlineData(M.MZ800)]
    public void EveryMappedCharacterReachesItsCell(MachineType m)
    {
        var expected = m switch
        {
            M.MZ700 => Mz700CharMap.Defaults.ToDictionary(p => p.Key, p => ($"{p.Value.Row},{p.Value.Col}", p.Value.MzShift)),
            M.MZ80A => Mz80aCharMap.Defaults.ToDictionary(p => p.Key, p => ($"{p.Value.Strobe},{p.Value.Bit}", p.Value.MzShift)),
            _ => Mz800CharMap.Defaults.ToDictionary(p => p.Key, p => ($"{p.Value.Strobe},{p.Value.Bit}", p.Value.MzShift)),
        };
        Assert.True(expected.Count > 80, $"only {expected.Count} characters mapped");
        var rig = new KeyboardRig(m);
        foreach (var (c, (cell, shift)) in expected)
        {
            rig.Down(HostKey.A, c);
            rig.Frames(2);
            Assert.True((shift ? WithShift(m, cell) : cell) == rig.Scan(), $"'{c}' gave {rig.Scan()}");
            rig.Up(HostKey.A);
            Assert.Equal("", rig.Scan());
        }
    }

    [Theory]
    [InlineData(M.MZ700), InlineData(M.MZ80A), InlineData(M.MZ800)]
    public void UnmappedOrUnpairedCharacterIsDropped(MachineType m)
    {
        var rig = new KeyboardRig(m);
        rig.Down(HostKey.A, 'é');
        rig.Up(HostKey.A);
        rig.Text('a');                 // no key down before it
        rig.Down(HostKey.A);
        rig.Up(HostKey.A);
        rig.Text('a');                 // its key is already up
        rig.Frames(3);
        Assert.Equal("", rig.Scan());
    }

    [Theory]
    [InlineData(M.MZ700, "4,7", "4,6"), InlineData(M.MZ800, "4,7", "4,6")]
    public void RolloverKeepsBothKeysUntilEachComesUp(MachineType m, string a, string b)
    {
        var rig = new KeyboardRig(m);
        rig.Down(HostKey.A, 'a');
        rig.Down(HostKey.B, 'b');
        Assert.Equal($"{b} {a}", rig.Scan());
        rig.Up(HostKey.A);
        Assert.Equal(b, rig.Scan());
        rig.Up(HostKey.B);
        Assert.Equal("", rig.Scan());
    }

    [Theory]
    [InlineData(M.MZ700, "4,7"), InlineData(M.MZ800, "4,7")]
    public void AutoRepeatChangesNothing(MachineType m, string a)
    {
        var rig = new KeyboardRig(m);
        rig.Down(HostKey.A, 'a');
        for (int i = 0; i < 5; i++)
        {
            Assert.True(rig.Down(HostKey.A, 'a'));
            Assert.Equal(a, rig.Scan());
        }
        rig.Up(HostKey.A);
        Assert.Equal("", rig.Scan());
    }

    // --- SHIFT ---

    [Theory]
    [InlineData(M.MZ700), InlineData(M.MZ80A), InlineData(M.MZ800)]
    public void ShiftAloneIsNotPassedOn(MachineType m)
    {
        var rig = new KeyboardRig(m);
        Assert.False(rig.Down(HostKey.ShiftKey | Shift));
        rig.Frames(3);
        Assert.Equal("", rig.Scan());
        rig.Up(HostKey.ShiftKey);
        Assert.Equal("", rig.Scan());
    }

    [Theory]
    // UK Shift+' types @, which is an unshifted key on every machine.
    [InlineData(M.MZ700, "1,5"), InlineData(M.MZ800, "1,5"), InlineData(M.MZ80A, "6,4")]
    public void PcShiftDoesNotLeakIntoAnUnshiftedCharacter(MachineType m, string at)
    {
        var rig = new KeyboardRig(m);
        rig.Down(HostKey.ShiftKey | Shift);
        rig.Down(HostKey.Oem7 | Shift, '@');
        Assert.Equal(at, rig.Scan());
        rig.Up(HostKey.ShiftKey);            // Shift let go first
        Assert.Equal(at, rig.Scan());
        rig.Up(HostKey.Oem7);
        Assert.Equal("", rig.Scan());
    }

    [Theory]
    [InlineData(M.MZ700, "5,7"), InlineData(M.MZ800, "5,7")]
    public void ShiftLetGoFirstLeavesTheShiftedCharacterShifted(MachineType m, string one)
    {
        var rig = new KeyboardRig(m);
        rig.Down(HostKey.ShiftKey | Shift);
        rig.Down(HostKey.D1 | Shift, '!');
        rig.Frames(2);
        rig.Up(HostKey.ShiftKey);
        Assert.Equal(WithShift(m, one), rig.Scan());
        rig.Up(HostKey.D1);
        Assert.Equal("", rig.Scan());
    }

    [Theory]
    [InlineData(M.MZ700, "7,3"), InlineData(M.MZ800, "7,3"), InlineData(M.MZ80A, "7,5")]
    public void SpecialKeyFollowsPcShift(MachineType m, string right)
    {
        var rig = new KeyboardRig(m);
        rig.Down(HostKey.ShiftKey | Shift);
        rig.Down(HostKey.Right | Shift);
        rig.Frames(2);
        Assert.Equal(WithShift(m, right), rig.Scan());
        rig.Up(HostKey.ShiftKey);
        Assert.Equal(right, rig.Scan());
        rig.Up(HostKey.Right);
        Assert.Equal("", rig.Scan());
    }

    [Theory]
    // The core takes the flags as given (v1.6 Phase 1.3): a front end
    // whose host reports them late corrects them first. Until then the
    // MZ-700 and MZ-800 counted a Shift key-up as Shift released whatever
    // its flags said.
    [InlineData(M.MZ700, "7,3 8,0"), InlineData(M.MZ800, "7,3 8,0"), InlineData(M.MZ80A, "0,0 7,5")]
    public void ShiftFlagsAreTakenAsGiven(MachineType m, string cells)
    {
        var rig = new KeyboardRig(m);
        rig.Down(HostKey.Right | Shift);
        rig.Frames(2);
        rig.Up(HostKey.ShiftKey | Shift);    // a Shift key-up still flagged Shift
        Assert.Equal(cells, rig.Scan());
    }

    [Theory]
    [InlineData(M.MZ700), InlineData(M.MZ80A), InlineData(M.MZ800)]
    public void TextPairsWithTheLatestKeyDownOnly(MachineType m)
    {
        var expected = new KeyboardRig(m);
        expected.Down(HostKey.B, 'b');
        var rig = new KeyboardRig(m);
        rig.Down(HostKey.A);                 // its text never comes
        rig.Down(HostKey.B, 'b');
        Assert.Equal(expected.Scan(), rig.Scan());
        rig.Up(HostKey.A);
        Assert.Equal(expected.Scan(), rig.Scan());
        rig.Text('a');                       // nothing waits for it now
        Assert.Equal(expected.Scan(), rig.Scan());
        rig.Up(HostKey.B);
        Assert.Equal("", rig.Scan());
    }

    // --- special keys ---

    public static TheoryData<MachineType, HostKey, string> SpecialKeys()
    {
        var data = new TheoryData<MachineType, HostKey, string>();
        foreach (var m in new[] { M.MZ700, M.MZ800 })
            foreach (var (key, cell) in new[]
            {
                (HostKey.Enter, "0,0"), (HostKey.F12, "0,4"), (HostKey.F11, "0,6"),
                (HostKey.Left, "7,2"), (HostKey.Right, "7,3"), (HostKey.Down, "7,4"), (HostKey.Up, "7,5"),
                (HostKey.Back, "7,6"), (HostKey.Delete, "7,6"), (HostKey.Insert, "7,7"),
                (HostKey.ControlKey, "8,6"), (HostKey.Escape, "8,7"),
                (HostKey.F5, "9,3"), (HostKey.F4, "9,4"), (HostKey.F3, "9,5"), (HostKey.F2, "9,6"), (HostKey.F1, "9,7"),
            })
                data.Add(m, key, cell);
        data.Add(M.MZ800, HostKey.Tab, "0,3");
        foreach (var (key, cell) in new[]
        {
            (HostKey.F11, "0,1"), (HostKey.Escape, "0,7"), (HostKey.ControlKey, "0,7"),
            (HostKey.Delete, "1,2"), (HostKey.Back, "1,2"), (HostKey.Enter, "7,3"),
            (HostKey.Up, "7,4"), (HostKey.Right, "7,5"), (HostKey.Home, "7,7"),
        })
            data.Add(M.MZ80A, key, cell);
        return data;
    }

    [Theory, MemberData(nameof(SpecialKeys))]
    public void SpecialKeyPressesItsCellAtOnce(MachineType m, HostKey key, string cell)
    {
        var rig = new KeyboardRig(m);
        Assert.True(rig.Down(key));
        Assert.Equal(cell, rig.Scan());
        Assert.True(rig.Up(key));
        Assert.Equal("", rig.Scan());
    }

    [Theory]
    [InlineData(HostKey.Left, "7,5"), InlineData(HostKey.Down, "7,4"), InlineData(HostKey.Insert, "1,2")]
    public void Mz80aKeysWithTheirOwnShift(HostKey key, string cell)
    {
        var rig = new KeyboardRig(M.MZ80A);
        rig.Down(key);
        Assert.Equal("0,0", rig.Scan());
        rig.Frames(2);
        Assert.Equal($"0,0 {cell}", rig.Scan());
        rig.Up(key);
        Assert.Equal("", rig.Scan());
    }

    [Fact]
    public void Mz80aShiftDeleteStillDeletes()
    {
        var rig = new KeyboardRig(M.MZ80A);
        rig.Down(HostKey.Delete | Shift);
        rig.Frames(2);
        Assert.Equal("1,2", rig.Scan());
    }

    [Theory]
    // Shift + a special key: held back behind SHIFT except on the MZ-80A.
    [InlineData(M.MZ700, HostKey.F12, "8,0", "0,4 8,0")]
    [InlineData(M.MZ800, HostKey.F12, "8,0", "0,4 8,0")]
    [InlineData(M.MZ80A, HostKey.Home, "0,0 7,7", "0,0 7,7")]
    public void Today_StagingOfShiftedSpecialKeys(MachineType m, HostKey key, string atOnce, string later)
    {
        var rig = new KeyboardRig(m);
        rig.Down(key | Shift);
        Assert.Equal(atOnce, rig.Scan());
        rig.Frames(2);
        Assert.Equal(later, rig.Scan());
    }

    // --- letter case on the MZ-80A ---

    [Theory]
    [InlineData(false, 'a', false), InlineData(false, 'A', true)]
    [InlineData(true, 'a', true), InlineData(true, 'A', false)]
    public void Mz80aLetterCase(bool invert, char c, bool shifted)
    {
        var ini = $"[Keyboard.MZ80A]\nInvertLetterShift={invert}\n";
        var rig = new KeyboardRig(M.MZ80A, ini);
        rig.Down(HostKey.A | (char.IsUpper(c) ? Shift : 0), c);
        rig.Frames(2);
        Assert.Equal(shifted, rig.Scan().Split(' ').Contains("0,0"));
        // Digits and symbols don't swap.
        var plain = new KeyboardRig(M.MZ80A, ini);
        plain.Down(HostKey.Oem1, ';');
        Assert.Equal("6,2", plain.Scan());
    }

    // --- CTRL ---

    [Theory]
    [InlineData(M.MZ700, "8,6"), InlineData(M.MZ800, "8,6"), InlineData(M.MZ80A, "0,7")]
    public void Today_CtrlWithALetterReachesOnlyCtrl(MachineType m, string ctrl)
    {
        var rig = new KeyboardRig(m);
        rig.Down(HostKey.ControlKey | Ctrl);
        rig.Down(HostKey.E | Ctrl, '\u0005');
        rig.Frames(3);
        Assert.Equal(ctrl, rig.Scan());
        rig.Up(HostKey.E | Ctrl);
        Assert.Equal(ctrl, rig.Scan());
        rig.Up(HostKey.ControlKey);
        Assert.Equal("", rig.Scan());
    }

    [Fact]
    public void Today_Mz80aAnyOtherKeyClearsCtrlWhileEscIsHeld()
    {
        var rig = new KeyboardRig(M.MZ80A);
        rig.Down(HostKey.Escape);
        Assert.Equal("0,7", rig.Scan());
        rig.Down(HostKey.Right);
        Assert.Equal("7,5", rig.Scan());     // Esc is still down
        rig.Up(HostKey.Right);
        Assert.Equal("", rig.Scan());
    }

    // --- overrides ---

    [Theory]
    [InlineData(M.MZ700), InlineData(M.MZ80A), InlineData(M.MZ800)]
    public void KeyOverrideBeatsSpecialKeyAndCharacter(MachineType m)
    {
        var rig = new KeyboardRig(m, Overrides(m, "F11=3,3,-\nA=3,4,-"));
        Assert.True(rig.Down(HostKey.F11));
        Assert.Equal("3,3", rig.Scan());
        rig.Up(HostKey.F11);
        Assert.True(rig.Down(HostKey.A, 'a'));
        Assert.Equal("3,4", rig.Scan());
        rig.Up(HostKey.A);
        Assert.Equal("", rig.Scan());
    }

    [Theory]
    [InlineData(M.MZ700), InlineData(M.MZ80A), InlineData(M.MZ800)]
    public void KeyOverrideWithModifiersBeatsThePlainOne(MachineType m)
    {
        var rig = new KeyboardRig(m, Overrides(m, "F6=3,3,f\nF6, Shift=3,4,f"));
        rig.Down(HostKey.F6);
        Assert.Equal("3,3", rig.Scan());
        rig.Up(HostKey.F6);
        rig.Down(HostKey.F6 | Shift);
        Assert.Equal("3,4", rig.Scan());
        rig.Up(HostKey.F6 | Shift);
        rig.Down(HostKey.F6 | HostKey.Alt);  // no such pair: the plain one
        Assert.Equal("3,3", rig.Scan());
    }

    [Theory]
    [InlineData(M.MZ700, 't', false, true), InlineData(M.MZ700, 'f', true, false), InlineData(M.MZ700, '-', true, true), InlineData(M.MZ700, '-', false, false)]
    [InlineData(M.MZ800, 't', false, true), InlineData(M.MZ800, 'f', true, false), InlineData(M.MZ800, '-', true, true), InlineData(M.MZ800, '-', false, false)]
    [InlineData(M.MZ80A, 't', false, true), InlineData(M.MZ80A, 'f', true, false), InlineData(M.MZ80A, '-', true, true), InlineData(M.MZ80A, '-', false, false)]
    public void KeyOverrideShiftOnOffOrFollowing(MachineType m, char rule, bool pcShift, bool mzShift)
    {
        var rig = new KeyboardRig(m, Overrides(m, $"F6=3,3,{rule}"));
        rig.Down(HostKey.F6 | (pcShift ? Shift : 0));
        rig.Frames(2);
        Assert.Equal(mzShift ? WithShift(m, "3,3") : "3,3", rig.Scan());
        rig.Up(HostKey.F6);
        Assert.Equal("", rig.Scan());
    }

    [Theory]
    [InlineData(M.MZ700, "8,0"), InlineData(M.MZ800, "8,0"), InlineData(M.MZ80A, "0,0 3,3")]
    public void Today_StagingOfShiftedOverrides(MachineType m, string atOnce)
    {
        var rig = new KeyboardRig(m, Overrides(m, "F6=3,3,t"));
        rig.Down(HostKey.F6);
        Assert.Equal(atOnce, rig.Scan());
    }

    [Theory]
    [InlineData(M.MZ700), InlineData(M.MZ80A), InlineData(M.MZ800)]
    public void CharacterOverrideAndSuppression(MachineType m)
    {
        // 'a' moves to (3,3); 'b' is switched off.
        var rig = new KeyboardRig(m, CharOverrides(m, "0061=3,3,f\n0062=-"));
        rig.Down(HostKey.A, 'a');
        Assert.Equal("3,3", rig.Scan());
        rig.Up(HostKey.A);
        rig.Down(HostKey.B, 'b');
        rig.Frames(3);
        Assert.Equal("", rig.Scan());
        // The next session doesn't inherit them.
        var next = new KeyboardRig(m);
        next.Down(HostKey.B, 'b');
        Assert.NotEqual("", next.Scan());
    }

    // --- letting go ---

    [Theory]
    [InlineData(M.MZ700), InlineData(M.MZ80A), InlineData(M.MZ800)]
    public void LosingFocusReleasesEverythingHeld(MachineType m)
    {
        var rig = new KeyboardRig(m);
        rig.Down(HostKey.ControlKey | Ctrl);
        rig.Down(HostKey.ShiftKey | Ctrl | Shift);
        rig.Down(HostKey.Right | Shift);
        rig.Down(HostKey.Oem7, '\'');
        rig.LoseFocus();
        Assert.Equal("", rig.Scan());
        rig.Frames(3);                       // a waiting key doesn't land later
        Assert.Equal("", rig.Scan());
        rig.Text('a');
        Assert.Equal("", rig.Scan());
        rig.Down(HostKey.Right);             // and the next key works as usual
        Assert.Equal(m == M.MZ80A ? "7,5" : "7,3", rig.Scan());
    }

    [Theory]
    [InlineData(M.MZ700), InlineData(M.MZ80A), InlineData(M.MZ800)]
    public void ResetReleasesEverythingHeld(MachineType m)
    {
        var rig = new KeyboardRig(m);
        rig.Down(HostKey.ControlKey | Ctrl);
        rig.Down(HostKey.Right);
        rig.Down(HostKey.Oem7, '\'');
        rig.Reset();
        Assert.Equal("", rig.Scan());
    }
}
