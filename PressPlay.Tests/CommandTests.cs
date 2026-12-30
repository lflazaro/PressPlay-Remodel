using System.IO;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using PressPlay.Commands;
using PressPlay.Controls;
using PressPlay.Export;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Views;

namespace PressPlay.Tests;

public class CommandTests
{
    // ── Keys ────────────────────────────────────────────────────────────────

    [Fact]
    public void Keys_are_written_as_people_know_them()
    {
        Assert.Equal("Ctrl+Shift+S", new Shortcut(Key.S, ModifierKeys.Control | ModifierKeys.Shift).ToString());
        Assert.Equal(new[] { "Space", "Del", "+", "←", "F8", "1" }, new[] { Key.Space, Key.Delete, Key.OemPlus, Key.Left, Key.F8, Key.D1 }.Select(k => new Shortcut(k).ToString()));
    }

    [Fact]
    public void Writing_never_plays_or_deletes_anything() => Sta.Run(() =>
    {
        Shortcut play = new(Key.Space), shuttle = new(Key.L), delete = new(Key.Delete), save = new(Key.S, ModifierKeys.Control), copy = new(Key.C, ModifierKeys.Control), outline = new(Key.F8), left = new(Key.Left);
        var box = new TextBox();
        foreach (var key in new[] { play, shuttle, delete, copy, left }) Assert.True(CommandSet.BelongsTo(box, key), key.ToString());
        foreach (var key in new[] { save, outline }) Assert.False(CommandSet.BelongsTo(box, key), key.ToString());
        Assert.False(CommandSet.BelongsTo(new TextBox { IsReadOnly = true }, play));
        Assert.True(CommandSet.BelongsTo(new Slider(), left));
        Assert.False(CommandSet.BelongsTo(new Slider(), play));
        // Space on a button that has just been clicked goes on playing the story.
        Assert.False(CommandSet.BelongsTo(new Button(), play));
        Assert.False(CommandSet.BelongsTo(null, delete));
        Assert.True(CommandSet.BelongsTo(new OwnsArrows(), left));
        Assert.False(CommandSet.BelongsTo(new OwnsArrows(), play));
    });

    private sealed class OwnsArrows : Border, IOwnKeys
    {
        public bool Owns(Shortcut key) => key.Key is Key.Left or Key.Right;
    }

    [Fact]
    public void Commands_run_when_they_can_and_say_when_they_fail() => Sta.Run(() =>
    {
        int runs = 0;
        bool can = false;
        var commands = new CommandSet();
        commands.Add(new AppCommand { Id = "one", Name = "One", Group = "", Run = () => runs++, Can = () => can, Keys = new[] { new Shortcut(Key.F5) } });
        commands.Add(new AppCommand { Id = "bad", Name = "Bad", Group = "", Run = () => throw new IOException("The disk is full.") });
        // The same key twice is a mistake of ours, to be found at once.
        Assert.Throws<ArgumentException>(() => commands.Add(new AppCommand { Id = "two", Name = "Two", Group = "", Run = () => { }, Keys = new[] { new Shortcut(Key.F5) } }));
        commands.Run("one");
        Assert.Equal(0, runs);
        can = true;
        commands.Run("one");
        Assert.Equal(1, runs);
        string? told = null;
        commands.Failed += text => told = text;
        commands.Run("bad");
        Assert.Equal("Bad: The disk is full.", told);

        using var source = new HwndSource(new HwndSourceParameters("keys") { WindowStyle = 0 });
        KeyEventArgs Press(Key key) => new(Keyboard.PrimaryDevice, source, 0, key);
        Assert.True(commands.Handle(Press(Key.F5)));
        Assert.False(commands.Handle(Press(Key.F6)));
        Assert.False(commands.Handle(Press(Key.F5), c => c.Id != "one"));
        Assert.Equal(2, runs);
    });

    [Fact]
    public void Every_icon_is_drawn() => Assert.Empty(IconLibrary.Missing);

    // ── Dates ───────────────────────────────────────────────────────────────

    [Fact]
    public void Dates_as_people_write_them()
    {
        var usual = new TimeSpan(21, 0, 0);
        DateTime Read(string text)
        {
            Assert.True(DateBox.TryParse(text, usual, out var date), text);
            return date;
        }
        Assert.Equal(DateTime.Today + usual, Read("today"));
        Assert.Equal(DateTime.Today.AddDays(1) + new TimeSpan(15, 30, 0), Read("Tomorrow, 15:30"));
        Assert.Equal(new DateTime(2026, 5, 4, 21, 0, 0), Read("2026-05-04"));
        Assert.Equal(new DateTime(2026, 5, 4, 0, 0, 0), Read("2026-05-04 0:00"));
        Assert.Equal(new DateTime(2026, 5, 4, 18, 5, 0), Read("4 May 2026 18:05"));
        Assert.False(DateBox.TryParse("soon", usual, out _));
    }

    // ── Kinds of file ───────────────────────────────────────────────────────

    [Fact]
    public void Every_destination_puts_its_format_in_a_file_that_takes_it()
    {
        Assert.Equal(Delivery.Standard.Count, Delivery.Standard.Select(d => d.Id).Distinct().Count());
        foreach (var delivery in Delivery.Standard)
        {
            if (delivery.HasVideo) Assert.True(Containers.Accepts(delivery.Container, delivery.Codec), delivery.Name);
            else Assert.True(Containers.IsSound(delivery.Container), delivery.Name);
            if (delivery.HasAudio) Assert.Equal(delivery.AudioCodec, Containers.SoundFor(delivery.Container, delivery.AudioCodec));
        }
        Assert.Equal(("webm", "mov", "mp4", "gif"), (Containers.BestFor("vp9", "webm"), Containers.BestFor("prores", "mp4"), Containers.BestFor("av1", "ts"), Containers.BestFor("gif", "mp4")));
    }

    [Fact]
    public void Another_format_changes_only_the_destinations_that_allow_it()
    {
        Delivery web = Delivery.Standard.Single(d => d.Id == "web"), tv = Delivery.Standard.Single(d => d.Id == "tv-xdcam");
        var prores = new VideoEncoder("prores_ks", "", "prores");
        Assert.Same(tv, tv.With(prores));
        var changed = web.With(prores);
        Assert.Equal(("prores", "prores_ks", "mov", 0.0), (changed.Codec, changed.Encoder, changed.Container, changed.VideoMbps));
        var vp9 = web.With(new VideoEncoder("libvpx-vp9", "", "vp9"));
        Assert.Equal(("mp4", web.VideoMbps), (vp9.Container, vp9.VideoMbps));
        Assert.Same(web, web.With(new VideoEncoder("h264_nvenc", "", "h264")));
    }

    // ── Teleprompter ────────────────────────────────────────────────────────

    [Fact]
    public void The_teleprompter_shows_what_is_read_and_what_is_heard()
    {
        var project = new Project();
        foreach (var row in new[]
        {
            new RundownSegment { Kind = SegmentKind.Block, Title = "Market" },
            new RundownSegment { Title = "Opening", Script = " The market closes. " },
            new RundownSegment { Title = "No text yet" },
            new RundownSegment { Kind = SegmentKind.Soundbite, Title = "Rosa", Script = "We leave.", PlannedSeconds = 12 },
            new RundownSegment { Title = "Dropped", Script = "Not read.", IsFloated = true }
        })
            project.Rundown.Add(row);
        Assert.Equal(new[] { ("BLOCK 1 · MARKET", ""), ("OPENING", "The market closes."), ("▸ Rosa  0:12", "") }, TeleprompterWindow.PartsOf(project).Select(p => (p.Heading, p.Text)));
    }

    [Fact]
    public void The_marks_of_a_pasted_script_are_not_read_aloud()
    {
        static (string, string)[] Shown(string text) => TeleprompterWindow.PartsOf(text).Select(p => (p.Heading, p.Text)).ToArray();
        Assert.Equal(new[] { ("VOICE-OVER", "The market closes at noon."), ("▸ Rosa  0:01", ""), ("STAND-UP", "“We leave,” they say.\nAnd tomorrow?") },
            Shown("VO: The market closes at noon.\r\n\r\nSOT (Rosa): We leave tomorrow.\r\n\r\nSTAND-UP\r\n“We leave,” they say.\r\nAnd tomorrow?"));
        // What isn't a script stays as it is, with its paragraphs.
        Assert.Equal(new[] { ("", "Good evening.\n\nThis is what we know: nothing.") }, Shown("Good evening.\n\nThis is what we know: nothing."));
        // Nothing to read in it: better the text than an empty screen.
        Assert.Equal(new[] { ("", "VO:") }, Shown("VO:"));
    }

    [Fact]
    public void Texts_for_the_teleprompter_come_in_any_format() => Sta.Run(() =>
    {
        using var folder = new TemporaryFolder();
        File.WriteAllText(folder["a.txt"], "Buenas noches, España.\n");
        File.WriteAllBytes(folder["b.txt"], System.Text.Encoding.Latin1.GetBytes("Buenas noches, España."));
        // As the previous version saved them.
        File.WriteAllText(folder["c.rttp"], @"{\rtf1\ansi\ansicpg1252{\fonttbl{\f0 Arial;}}\f0\fs48 Buenas noches, Espa\'f1a.\par}");
        foreach (var name in new[] { "a.txt", "b.txt", "c.rttp" })
            Assert.Equal("Buenas noches, España.", TeleprompterWindow.ReadText(folder[name]));
    });
}
