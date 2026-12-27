using M = MZRaku.Core.MachineType;

namespace MZRaku.Core.Tests;

/// <summary>
/// What the auto-typers put on the matrix, frame by frame, with the test
/// scanning once a frame as a ROM waiting for a key does. Pacing stays
/// per machine through the v1.6 rework.
/// </summary>
public class AutoTyperTests
{
    [Theory]
    [InlineData(M.MZ700), InlineData(M.MZ800)]
    public void ScanWatchingTyperMovesOnOnceTheKeyIsReadTwice(MachineType m)
    {
        var rig = new KeyboardRig(m);
        rig.Type("A!");
        // A down until read in two frames (the ROM reads a key again to
        // confirm it), up; then SHIFT a frame ahead of the 1 key.
        Assert.Equal(new[] { "4,7 x2", "- x2", "8,0 x1", "5,7 8,0 x2", "- x3" }, rig.ScanFrames(10));
    }

    [Theory]
    [InlineData(M.MZ700), InlineData(M.MZ800)]
    public void ScanWatchingTyperGivesUpAfterTenFramesUnread(MachineType m)
    {
        var rig = new KeyboardRig(m);
        rig.Type("A");
        rig.Frames(11);                      // nobody scans
        Assert.Equal("", rig.Scan());        // given up

        rig = new KeyboardRig(m);
        rig.Type("A");
        rig.Frames(10);
        Assert.Equal("4,7", rig.Scan());     // still held a frame earlier
    }

    [Theory]
    [InlineData(M.MZ700), InlineData(M.MZ800)]
    public void ScanWatchingTyperGivesUpWaitingForTheSecondRead(MachineType m)
    {
        var rig = new KeyboardRig(m);
        rig.Type("A");
        rig.Frames(1);
        Assert.Equal("4,7", rig.Scan());     // read once
        rig.Frames(11);                      // never again
        Assert.Equal("", rig.Scan());

        rig = new KeyboardRig(m);
        rig.Type("A");
        rig.Frames(1);
        rig.Scan();
        rig.Frames(10);
        Assert.Equal("4,7", rig.Scan());     // still held a frame earlier
    }

    [Theory]
    [InlineData(M.MZ700), InlineData(M.MZ800)]
    public void ScanWatchingTyperWaitsThirtyFramesAfterCr(MachineType m)
    {
        var rig = new KeyboardRig(m);
        rig.Type("\rA");
        Assert.Equal(new[] { "0,0 x2", "- x32", "4,7 x2", "- x2" }, rig.ScanFrames(38));
    }

    [Fact]
    public void Mz80aTyperWorksOnFixedTimes()
    {
        var rig = new KeyboardRig(M.MZ80A);
        rig.Type(";=");
        // Key held 4, up 3 and a frame to fetch the next; SHIFT 2 ahead.
        Assert.Equal(new[] { "6,2 x4", "- x4", "0,0 x2", "0,0 6,6 x4", "- x2" }, rig.ScanFrames(16));
    }

    [Fact]
    public void Mz80aTyperWaitsAfterCrForAFullScan()
    {
        var rig = new KeyboardRig(M.MZ80A);
        rig.Type("\r;");
        Assert.Equal(new[] { "7,3 x4", "- x4", "6,2 x4" }, rig.ScanFrames(12));

        // With no scan it waits 120 frames before the next key.
        rig = new KeyboardRig(M.MZ80A);
        rig.Type("\r;");
        rig.Frames(5 + 120);                 // held 4, up on the 5th
        Assert.Equal(0xFF, rig.ReadStrobe(6));
        rig.Frames(1);
        Assert.Equal(0xFB, rig.ReadStrobe(6));
    }

    [Theory]
    [InlineData(M.MZ700, "4,7"), InlineData(M.MZ800, "4,7"), InlineData(M.MZ80A, "6,2")]
    public void LosingFocusLeavesTheTypersKeyAlone(MachineType m, string cell)
    {
        var rig = new KeyboardRig(m);
        rig.Type(m == M.MZ80A ? ";" : "A");
        rig.Frames(1);
        rig.LoseFocus();
        Assert.Equal(cell, rig.Scan());
    }

    [Theory]
    // A live key's SHIFT rule overwrites the SHIFT the typer had set.
    [InlineData(M.MZ700, "5,7"), InlineData(M.MZ800, "5,7")]
    public void Today_LiveKeyClearsTheTypersShift(MachineType m, string one)
    {
        var rig = new KeyboardRig(m);
        rig.Type("!");
        rig.Frames(1);
        Assert.Equal("8,0", rig.Scan());
        rig.Down(HostKey.A, 'a');
        rig.Up(HostKey.A);
        rig.Frames(1);
        Assert.Equal(one, rig.Scan());       // 1 is typed, not !
    }
}
