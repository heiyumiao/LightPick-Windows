using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Collections.Generic;

static class Checks
{
    [STAThread]
    static void Main()
    {
        var app = new Application();
        string dir = Path.Combine(Path.GetTempPath(), "LightPickTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string fresh = Library.Profile(dir, "test phone");
            if (!Path.GetFileName(fresh).StartsWith("device-") || fresh.Contains("test phone"))
                throw new Exception("Expected a model-independent profile name");
            File.WriteAllText(Path.Combine(dir, "testphone-video.tsv"), "");
            if (Library.Profile(dir, "test phone") != Path.Combine(dir, "testphone.tsv"))
                throw new Exception("Legacy video profile was not located");
            var picker = new Picker(Path.Combine(dir, "test.tsv"));
            picker.TestState();
            Console.WriteLine("LightPick checks passed");
        }
        finally
        {
            foreach (string f in Directory.GetFiles(dir, "test*"))
                File.Delete(f);
            Directory.Delete(dir, false);
            app.Shutdown();
        }
    }
}

partial class Picker
{
    static void Verify(bool ok, string name)
    {
        if (!ok)
            throw new Exception("Failed: " + name);
        Console.WriteLine("OK  " + name);
    }

    // This test never shows the window or connects to a phone.
    public void TestState()
    {
        SelectMode(false);
        Verify(B("Videos") != null && B("Photos") != null && B("Play") != null, "merged window");
        string imageFile = DataFile(Camera);
        Verify(DataFile("Pictures") != imageFile, "per-album storage");
        var a = new MediaItem
        {
            Name = "one.jpg",
            Size = 123,
            Mark = 1
        };
        var b = new MediaItem
        {
            Name = "two.jpg",
            Size = 321,
            Mark = 2
        };
        var c = new MediaItem
        {
            Name = "three.jpg",
            Size = 456
        };
        all = new List<MediaItem>
        {
            a,
            b,
            c
        };
        state.Cuts.Add(c.Id);
        Verify(state.Save(all, b, 0), "write selections");
        var again = new Picks(imageFile);
        a.Mark = b.Mark = 0;
        again.Apply(all);
        Verify(a.Mark == 1 && b.Mark == 2 && c.Mark == 0 && again.Last == b.Id && again.Cuts.Contains(c.Id), "restore marks, section and cursor");
        SelectMode(true);
        Verify(defaultFile.EndsWith("test-video.tsv") && state.Mode == 2, "legacy video filename and default month view");
        state.Apply(all);
        Verify(all.All(x => x.Mark == 0), "video state isolated");
        var videoItem = new MediaItem
        {
            Name = "video.mp4",
            Size = 77,
            Mark = 1
        };
        Verify(state.Save(new List<MediaItem> { videoItem }, videoItem, 0), "save video selection");
        SelectMode(false);
        state.Apply(all);
        Verify(a.Mark == 1 && b.Mark == 2 && c.Mark == 0, "photo state survives switching");
        // Exercise the live group actions against synthetic entries.
        board = true;
        anchor = a;
        groups.Add(all);
        FinishGroup(all, 1);
        Verify(b.Mark == 2 && a.Mark == 1 && c.Mark == 1, "keep remaining preserves explicit skips");
        Verify(history.Peek().Before.Count == 1 && history.Peek().Before[c] == 0, "only pending item recorded for undo");
        c.Mark = 0;
        FinishGroup(all, 2);
        Verify(a.Mark == 1 && b.Mark == 2 && c.Mark == 2, "skip remaining preserves explicit keeps");
        SelectMode(true);
        videoItem.Mark = 0;
        state.Apply(new List<MediaItem> { videoItem });
        Verify(videoItem.Mark == 1, "restore video selection");
        Verify(Clips.Stamp(65) == "01:05" && Clips.Stamp(3661) == "1:01:01", "video timeline");
        Clips.Closing = true;
        lib.Shutdown();
    }
}
