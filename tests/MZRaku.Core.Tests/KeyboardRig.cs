// The char-map overrides are statics that every new session replaces, so
// two rigs can't run at once.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace MZRaku.Core.Tests;

/// <summary>
/// One machine with no firmware, driven the way a front end drives it
/// (host key events into <see cref="EmulatorSession"/>) and read the way
/// the machine's ROM reads it: a strobe written to the 8255's port A,
/// then the column bits from port B. Nothing here looks inside the
/// keyboard classes, so the tests hold while those are rewritten.
/// </summary>
internal sealed class KeyboardRig
{
    private const ushort IdleLoop = 0x2000;   // plain RAM on all three machines

    private readonly EmulatorSession _session;

    public MachineType Machine { get; }

    /// <param name="machine">The machine to create.</param>
    /// <param name="ini">settings.ini text, for overrides and options.</param>
    public KeyboardRig(MachineType machine, string ini = "")
    {
        Machine = machine;
        // A --settings= file is read-only, so no settings.ini is written.
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, ini);
            var settings = Settings.Load(path);
            settings.CurrentMachine = machine;
            _session = new EmulatorSession(settings);
        }
        finally { File.Delete(path); }

        _session.Active.Reset();
        // With no ROM the CPU needs something harmless to run: JR $.
        _session.Active.Mem.Write(IdleLoop, 0x18);
        _session.Active.Mem.Write(IdleLoop + 1, 0xFE);
        _session.Active.Cpu.PC = IdleLoop;
    }

    // --- host side ---

    /// <summary>A key going down, with the character it typed, if any.</summary>
    public bool Down(HostKey key, char? text = null)
    {
        bool handled = _session.KeyDown(key);
        if (text is char c) _session.KeyPress(c);
        return handled;
    }

    public void Text(char c) => _session.KeyPress(c);
    public bool Up(HostKey key) => _session.KeyUp(key);
    public void LoseFocus() => _session.ReleaseHostKeys();
    public void Reset() => _session.Active.Reset();

    public void Frames(int n)
    {
        for (int i = 0; i < n; i++) _session.Active.RunFrame();
    }

    // --- auto-typer ---

    public void Type(string s)
    {
        if (_session.Mz700 is { } a) a.Keyboard.AutoType.TypeString(s);
        else if (_session.Mz800 is { } b) b.Keyboard.AutoType.TypeString(s);
        else
            // The MZ-80A has only TypePress in public; its TypeString
            // folds capitals onto the unshifted keys, as here.
            foreach (var c in s)
                _session.Mz80a!.Keyboard.TypePress(
                    c == '\r' ? new Mz80aCharMap.Press(7, 3, false)
                    : Mz80aCharMap.TryLookup(char.ToLowerInvariant(c), out var p) ? p
                    : throw new ArgumentException($"no MZ-80A key types '{c}'"));
    }

    // --- machine side ---

    /// <summary>Port B for one strobe, as the ROM's key scan reads it.</summary>
    public byte ReadStrobe(int strobe)
    {
        if (_session.Mz800 is { } mz800)
        {
            // MZ-800 ports; the $E000 window needs the high ROM banked in.
            mz800.Io.Out(0xD0, (byte)strobe);
            return mz800.Io.In(0xD1);
        }
        _session.Active.Mem.Write(0xE000, (byte)strobe);
        return _session.Active.Mem.Read(0xE001);
    }

    /// <summary>
    /// Scan all ten strobes and list the pressed cells: "8,0 5,1", or ""
    /// for none, in strobe then bit order.
    /// </summary>
    public string Scan()
    {
        var pressed = new List<string>();
        for (int strobe = 0; strobe < 10; strobe++)
        {
            byte columns = ReadStrobe(strobe);
            for (int bit = 0; bit < 8; bit++)
                if ((columns & (1 << bit)) == 0) pressed.Add($"{strobe},{bit}");
        }
        return string.Join(" ", pressed);
    }

    /// <summary>
    /// Run frames, scanning after each as a waiting ROM would, and list
    /// each scan that differs from the one before with how many frames
    /// it lasted: "8,0 x2".
    /// </summary>
    public List<string> ScanFrames(int frames)
    {
        var runs = new List<(string Cells, int Count)>();
        for (int i = 0; i < frames; i++)
        {
            Frames(1);
            var s = Scan();
            if (runs.Count > 0 && runs[^1].Cells == s) runs[^1] = (s, runs[^1].Count + 1);
            else runs.Add((s, 1));
        }
        return runs.Select(r => $"{(r.Cells == "" ? "-" : r.Cells)} x{r.Count}").ToList();
    }
}
