using System.Diagnostics;
using System.Globalization;
using FluentAssertions;
using Prybar.Tests.Probes;

namespace Prybar.Native.Tests;

/// <summary>The texts here are invented.</summary>
public sealed class PeResourcesTests
{
    private static byte[] Image(byte[] section) => TestPe.Create(["USER32.dll"], extras: new TestPe.Extras { Resources = section });

    private static PeResources Read(params IReadOnlyList<TestResource> resources) => PeImage.Read(Image(TestResources.Section(resources)))!.Resources;

    /// <summary>What rc.exe of the Windows SDK makes of a menu, a dialog and so on, so that the tests do not only rest on <see cref="TestResources"/>.</summary>
    private static class Compiled
    {
        /* 101 MENU BEGIN POPUP "&File" BEGIN MENUITEM "&Open...\tCtrl+O", 40001  MENUITEM "&Save", 40002, GRAYED  MENUITEM SEPARATOR
           POPUP "&Recent" BEGIN MENUITEM "Valve &1", 40010, CHECKED  MENUITEM "Valve &2", 40011, INACTIVE END  MENUITEM "E&xit", 40003 END
           POPUP "&Help", GRAYED BEGIN MENUITEM "&About ""ValvePanel""", 40004 END  MENUITEM "&Stop", 40005 END */
        public static readonly byte[] Menu = Convert.FromBase64String("AAAAABAAJgBGAGkAbABlAAAAAABBnCYATwBwAGUAbgAuAC4ALgAJAEMAdAByAGwAKwBPAAAAAQBCnCYAUwBhAHYAZQAAAAAAAAAAABAAJgBSAGUAYwBlAG4AdAAAAAgASpxWAGEAbAB2AGUAIAAmADEAAACCAEucVgBhAGwAdgBlACAAJgAyAAAAgABDnEUAJgB4AGkAdAAAABEAJgBIAGUAbABwAAAAgABEnCYAQQBiAG8AdQB0ACAAIgBWAGEAbAB2AGUAUABhAG4AZQBsACIAAACAAEWcJgBTAHQAbwBwAAAA");

        /* VALVEMENU MENUEX BEGIN POPUP "&View", 500, MFT_STRING, MFS_ENABLED, 77 BEGIN MENUITEM "&Pressure", 40020, MFT_RADIOCHECK, MFS_CHECKED
           MENUITEM "", 0, MFT_SEPARATOR  MENUITEM "&Flow rate", 40021, MFT_STRING, MFS_GRAYED | MFS_DEFAULT  POPUP "&More" BEGIN MENUITEM "&Odd", 40022 END END
           MENUITEM "&Refresh\tF5", 40023 END */
        public static readonly byte[] MenuEx = Convert.FromBase64String("AQAEAAAAAAAAAAAAAAAAAPQBAAABACYAVgBpAGUAdwAAAAAATQAAAAACAAAIAAAAVJwAAAAAJgBQAHIAZQBzAHMAdQByAGUAAAAAAAAIAAAAAAAAAAAAAAAAAAAAAAAAAxAAAFWcAAAAACYARgBsAG8AdwAgAHIAYQB0AGUAAAAAAAAAAAAAAAAAAACBACYATQBvAHIAZQAAAAAAAAAAAAAAAAAAAAAAVpwAAIAAJgBPAGQAZAAAAAAAAAAAAAAAV5wAAIAAJgBSAGUAZgByAGUAcwBoAAkARgA1AAAAAAA=");

        /* 102 DIALOG with CAPTION "Valve settings", MENU 101, a font, and the controls that the test names. */
        public static readonly byte[] Dialog = Convert.FromBase64String("wADAgAAAAAANAAAAAADIAGQA//9lAAAAVgBhAGwAdgBlACAAcwBlAHQAdABpAG4AZwBzAAAACABNAFMAIABTAGgAZQBsAGwAIABEAGwAZwAAAAAAAAACUAAAAAAFAAUAKAAKAP////+CACYATgBhAG0AZQA6AAAAAAAAAIAAgVAAAAAAMgAFAGQADADpA///gQAAAAAAAAAgAIFQAAAAADIAFABkAAwA6gP//4EAAAAAAAAAAwABUAAAAAAFACMAUAAKAOsD//+AACYAQQB1AHQAbwBtAGEAdABpAGMAAAAAAAAACQAAUAAAAAAFAC0AUAAKAOwD//+AACYAVwBhAHQAZQByAAAAAAAAAAcAAFAAAAAAAgAoAGQAHgD/////gABNAGUAZABpAHUAbQAAAAAAAAADAABQAAAAAAUAPABQADwA7QP//4UAAAAAAAAAAQCAUAAAAAAFADwAUAA8AO4D//+DAAAAAAAAAAMAAFAAAAAAlgAFABQAFAD/////ggD//2kAAAAAAIBQAAAAAAUAUABkAAoA7wNtAHMAYwB0AGwAcwBfAHAAcgBvAGcAcgBlAHMAcwAzADIAAAAAAAAAAAAAAAFQAAAAAAUAUABkAAoA8ANWAGEAbAB2AGUARwBhAHUAZwBlAAAARABhAHQAYQAAAAAAAQABUAAAAABkAFAAKAAOAAEA//+AAE8ASwAAAAAAAAAAAAFYAAAAAJYAUAAoAA4AAgD//4AAQwBhAG4AYwBlAGwAAAAAAA==");

        /* 103 DIALOGEX with CAPTION "About ValvePanel", a font, CTEXT "Version 2", 1010, a control "ValveGauge" with data, and DEFPUSHBUTTON "&Close", IDOK. */
        public static readonly byte[] DialogEx = Convert.FromBase64String("AQD//zcAAAAAAAAASADAgAMAAAAAAMgAZAAAAAAAQQBiAG8AdQB0ACAAVgBhAGwAdgBlAFAAYQBuAGUAbAAAAAgAkAEAAU0AUwAgAFMAaABlAGwAbAAgAEQAbABnAAAACQAAAAAAAAABAAJQBQAFACgACgDyAwAA//+CAFYAZQByAHMAaQBvAG4AIAAyAAAAAAAAAAcAAAAAAAAAAAABUAUAUABkAAoA8wMAAFYAYQBsAHYAZQBHAGEAdQBnAGUAAABEAGEAdABhAAAABgABAAIAAwAAAAAAAAAAAAEAAVBkAFAAKAAOAAEAAAD//4AAJgBDAGwAbwBzAGUAAAAAAA==");

        /* 101 ACCELERATORS BEGIN "O", 40001, CONTROL, VIRTKEY  VK_F5, 40023, VIRTKEY  VK_DELETE, 40005, SHIFT, ALT, VIRTKEY  "^S", 40002  "a", 40004  "x", 40003, ALT END */
        public static readonly byte[] Shortcuts = Convert.FromBase64String("CQBPAEGcAAABAHQAV5wAABUALgBFnAAAAAATAEKcAAAAAGEARJwAAJAAeABDnAAA");

        /* STRINGTABLE BEGIN 102, "Valve %d is open.\nLook."  103, "Closed" END, as block 7 */
        public static readonly byte[] Strings = Convert.FromBase64String("AAAAAAAAAAAAAAAAFwBWAGEAbAB2AGUAIAAlAGQAIABpAHMAIABvAHAAZQBuAC4ACgBMAG8AbwBrAC4ABgBDAGwAbwBzAGUAZAAAAAAAAAAAAAAAAAAAAAAA");
    }

    private static string Shown(MenuEntry e) =>
        $"{string.Join(" > ", e.Under.Append(e.Text))}|{e.Number}{(e.IsSubmenu ? "|submenu" : "")}{(e.IsSeparator ? "|line" : "")}{(e.IsDisabled ? "|disabled" : "")}{(e.IsChecked ? "|checked" : "")}";

    private static string Shown(DialogControl c) => string.Join('|', [c.Kind ?? "?", c.Class ?? "", c.Number?.ToString(CultureInfo.InvariantCulture) ?? "", c.Text, .. c.Picture is { } p ? [$"picture {p}"] : (string[])[], .. c.States]);

    // ── Formats ──────────────────────────────────────────────────────────────

    [Fact]
    public void A_menu_has_its_texts_numbers_places_and_states()
    {
        var menus = Read(new TestResource(4, 101, Compiled.Menu)).Menus;

        menus.Should().OnlyContain(m => m.Menu == new ResourceName(101, null) && m.Language == 1033);
        menus.Select(Shown).Should().Equal("&File||submenu", "&File > &Open...\tCtrl+O|40001", "&File > &Save|40002|disabled", "&File > ||line", "&File > &Recent||submenu",
            "&File > &Recent > Valve &1|40010|checked", "&File > &Recent > Valve &2|40011|disabled", "&File > E&xit|40003", "&Help||submenu|disabled", "&Help > &About \"ValvePanel\"|40004", "&Stop|40005");
    }

    [Fact]
    public void A_menu_in_the_new_format_says_the_same()
    {
        var menus = Read(new TestResource(4, "VALVEMENU", Compiled.MenuEx)).Menus;

        menus.Should().OnlyContain(m => m.Menu == new ResourceName(0, "VALVEMENU"));
        menus.Select(Shown).Should().Equal("&View|500|submenu", "&View > &Pressure|40020|checked", "&View > ||line", "&View > &Flow rate|40021|disabled",
            "&View > &More||submenu", "&View > &More > &Odd|40022", "&Refresh\tF5|40023");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_entry_without_a_text_is_a_line_whatever_its_number_and_state(bool isNew)
    {
        TestMenu[] items = [new("&Open", 1), new("", 14, Flags: 9), new("", 0, [new("&In", 2)]), new("&Close", 3)];
        var data = isNew ? TestResources.MenuEx(items) : TestResources.Menu(items);
        if (isNew) // Without the flag for such a line, only the text says it.
            data = [.. data.Select((b, i) => i + 1 < data.Length && BitConverter.ToUInt16([data[i - (i & 1)], data[i - (i & 1) + 1]]) == 0x800 ? (byte)0 : b)];

        Read(new TestResource(4, 1, data)).Menus.Select(Shown).Should().Equal("&Open|1", "||line", "||submenu", " > &In|2", "&Close|3");
    }

    [Fact]
    public void A_dialog_has_its_title_and_controls_in_their_order()
    {
        var dialog = Read(new TestResource(5, 102, Compiled.Dialog)).Dialogs.Should().ContainSingle().Which;

        (dialog.Name.Number, dialog.Title, dialog.Menu).Should().Be((102u, "Valve settings", new ResourceName(101, null)));
        dialog.Controls.Select(Shown).Should().Equal("text|||&Name:", "text box||1001|", "text box||1002||password", "check box||1003|&Automatic", "radio button||1004|&Water", "group box|||Medium",
            "drop-down list||1005|", "list||1006|", "picture||||picture 105", "progress bar||1007|", "?|ValveGauge|1008|Data", "button||1|OK|default", "button||2|Cancel|disabled");
        dialog.Controls.Where(c => c.IsPassword).Should().ContainSingle().Which.Number.Should().Be(1002);
    }

    [Fact]
    public void A_dialog_in_the_new_format_says_the_same()
    {
        var dialog = Read(new TestResource(5, 103, Compiled.DialogEx)).Dialogs.Should().ContainSingle().Which;

        (dialog.Title, dialog.Menu).Should().Be(("About ValvePanel", null));
        dialog.Controls.Select(Shown).Should().Equal("text||1010|Version 2", "?|ValveGauge|1011|Data", "button||1|&Close|default");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Data_behind_a_control_does_not_move_the_next_one(bool isNew)
    {
        var data = TestResources.Dialog("Valves", [new("ValveGauge", "A", 5) { Extra = [1, 2, 3, 4, 5, 6] }, new(0x80, "B", 0xFFFF), new(0x81, "", 7, 0x08000000)], isNew, "VALVEMENU");

        var dialog = Read(new TestResource(5, "PANEL", data)).Dialogs.Should().ContainSingle().Which;

        (dialog.Name.Name, dialog.Menu).Should().Be(("PANEL", new ResourceName(0, "VALVEMENU")));
        dialog.Controls.Select(Shown).Should().Equal("?|ValveGauge|5|A", "button|||B", "text box||7||disabled|hidden");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_dialog_can_have_a_window_class_of_its_own(bool isNew)
    {
        ResourceName? ClassOf(object? window) => Read(new TestResource(5, 1, TestResources.Dialog("Valves", [], isNew, window: window))).Dialogs.Should().ContainSingle().Which.Class;

        ClassOf(null).Should().BeNull();
        ClassOf("ValveWindow").Should().Be(new ResourceName(0, "ValveWindow"));
        ClassOf(0x8002).Should().Be(new ResourceName(0x8002));
    }

    [Fact]
    public void Keys_that_are_also_a_letter_with_Ctrl_have_both_names()
    {
        Read(new TestResource(9, 1, TestResources.Shortcuts((0, 13, 1), (0, 9, 2), (0, 8, 3), (0, 27, 4), (0, 1, 5), (16, 13, 6), (1, 13, 7)))).Shortcuts.Select(s => s.Keys)
            .Should().Equal("Enter or Ctrl+M", "Tab or Ctrl+I", "Backspace or Ctrl+H", "Esc", "Ctrl+A", "Alt+Enter or Ctrl+Alt+M", "Enter");
    }

    [Fact]
    public void Shortcut_keys_have_names()
    {
        Read(new TestResource(9, 101, Compiled.Shortcuts)).Shortcuts.Select(s => $"{s.Keys}|{s.Number}")
            .Should().Equal("Ctrl+O|40001", "F5|40023", "Alt+Shift+Delete|40005", "Ctrl+S|40002", "\"a\"|40004", "Alt+\"x\"|40003");
        Read(new TestResource(9, 1, TestResources.Shortcuts((1, 0x70, 1), (9, 0xBB, 2), (13, 0x31, 3), (1, 0xE8, 4), (0, 0x20, 5), (1, 0x60, 6)))).Shortcuts.Select(s => s.Keys)
            .Should().Equal("F1", "Ctrl+Plus", "Ctrl+Shift+1", "key 0xe8", "\" \"", "Number pad 0");
    }

    [Fact]
    public void Strings_have_the_number_with_which_the_program_loads_them()
    {
        Read(new TestResource(6, 7, Compiled.Strings)).Strings.Should().Equal(new StringResource(102, "Valve %d is open.\nLook.", 1033), new StringResource(103, "Closed", 1033));
        // "rc /n" writes a zero behind each text, and a zero in a text separates its parts.
        Read(TestResources.Strings(1033, (0, "zero"), (65535, "last\0"), (17, "Text\0*.txt\0")).ToList()).Strings.Select(s => (s.Number, s.Text)).Should().Equal((0u, "zero"), (65535u, "last"), (17u, "Text\0*.txt"));
    }

    [Fact]
    public void Every_language_is_read()
    {
        Read([.. TestResources.Strings(1033, (103, "Closed")), .. TestResources.Strings(1031, (103, "Geschlossen"))]).Strings.Select(s => (s.Language, s.Text)).Should().Equal((1033, "Closed"), (1031, "Geschlossen"));
    }

    [Fact]
    public void What_is_not_read_is_counted()
    {
        byte[] data = [1];

        var resources = Read(new(3, 1, data), new(3, 2, data), new(3, 3, data), new(14, 105, data), new(14, 105, data, 1031), new(24, 1, data), new("SOUND", "OPEN", data), new("SOUND", 7, data), new(16, 1, data));

        resources.NotRead.Select(r => (r.Type, r.Count, string.Join(",", r.Names.Select(n => n.Name ?? $"{n.Number}")))).Should().Equal(
            (new ResourceName(14), 1, "105"), (new ResourceName(24), 1, "1"), (new ResourceName(0, "SOUND"), 2, "OPEN,7"));
        (resources.IsCut, resources.IsListDamaged, resources.Damaged.Count).Should().Be((false, false, 0));
    }

    [Fact]
    public void A_program_without_resources_has_none()
    {
        PeImage.Read(TestPe.Create(["USER32.dll"]))!.Resources.Should().BeEquivalentTo(new PeResources());
        // Such a header has fewer tables, and what stands behind them is something else.
        PeImage.Read(TestPe.Create(["USER32.dll"], directories: 2, extras: new TestPe.Extras { Resources = TestResources.Section(new TestResource(4, 101, Compiled.Menu)) }))!.Resources.Menus.Should().BeEmpty();
    }

    // ── Damage ───────────────────────────────────────────────────────────────

    [Fact]
    public void What_stands_before_the_damage_is_read_and_so_are_the_others()
    {
        var resources = Read(
            new(4, 101, Compiled.Menu[..100]), new(4, 102, Compiled.Menu) { Place = 0x7000_0000 }, new(4, 103, Compiled.Menu) { Size = 0x7FFF_FFFF }, new(4, 104, Compiled.Menu),
            new(5, 201, Compiled.Dialog[..100]), new(6, 7, Compiled.Strings[..70]), new(9, 301, Compiled.Shortcuts[..12]), new(6, "NAME", Compiled.Strings), new(4, 105, [9, 0, 0, 0]));

        resources.Menus.GroupBy(m => m.Menu.Number, m => m.Text).Select(g => (g.Key, g.Count())).Should().Equal((101u, 5), (103u, 11), (104u, 11));
        resources.Dialogs.Should().ContainSingle().Which.Title.Should().Be("Valve settings");
        resources.Strings.Should().ContainSingle().Which.Number.Should().Be(102);
        resources.Shortcuts.Should().ContainSingle();
        resources.Damaged.Select(d => (d.Kind, d.Name.Name ?? $"{d.Name.Number}")).Should().Equal((ResourceKind.Menu, "101"), (ResourceKind.Menu, "102"), (ResourceKind.Menu, "103"), (ResourceKind.Menu, "105"),
            (ResourceKind.Dialog, "201"), (ResourceKind.Text, "7"), (ResourceKind.Text, "NAME"), (ResourceKind.Shortcuts, "301"));
    }

    [Fact]
    public void A_loop_in_the_tree_ends()
    {
        var section = TestResources.Section(new TestResource(4, 101, Compiled.Menu), new TestResource(4, 102, Compiled.Menu));
        // The only entry of the root begins at 16, its offset at 20.
        foreach (var at in (int[])[20, 24 + 20, 24 + 28, 24 + 32 + 20])
        {
            var looped = (byte[])section.Clone();
            BitConverter.GetBytes(0x80000000).CopyTo(looped, at);

            var resources = PeImage.Read(Image(looped))!.Resources;

            (resources.IsListDamaged || resources.Damaged.Count > 0).Should().BeTrue();
        }
    }

    [Fact]
    public void Menus_in_menus_have_a_limit()
    {
        var item = new TestMenu("Valve", 1);
        for (var i = 0; i < 200; i++)
            item = new TestMenu("In", 0, [item]);

        foreach (var data in (byte[][])[TestResources.Menu(item), TestResources.MenuEx(item)])
        {
            var resources = Read(new TestResource(4, 1, data));
            resources.Menus.Count.Should().BeInRange(20, 100);
            resources.Damaged.Should().ContainSingle();
        }
    }

    [Fact]
    public void Very_many_items_have_a_limit_that_is_said()
    {
        var strings = TestResources.Strings(1033, [.. Enumerable.Range(0, 30_000).Select(n => (n, "valve " + n))]).ToList();

        var resources = Read(strings);

        resources.IsCut.Should().BeTrue();
        resources.Strings.Count.Should().BeInRange(10_000, 20_000);
        resources.Damaged.Should().BeEmpty();
    }

    [Fact]
    public void A_long_text_is_cut_and_counted()
    {
        var resources = Read([.. TestResources.Strings(1033, (1, new string('x', 4000)), (2, new string('y', 4001)), (3, "next"))]);

        resources.Strings.Select(s => s.Text.Length).Should().Equal(4000, 4000, 4);
        resources.CutTexts.Should().Be(1);
    }

    [Fact]
    public void A_long_name_is_cut_and_counted()
    {
        var resources = Read(new(4, new string('N', 200), Compiled.Menu), new(4, new string('M', 201), Compiled.Menu));

        resources.Menus.Select(m => m.Menu.Name!.Length).Distinct().Should().Equal(200);
        resources.CutNames.Should().Be(1);
    }

    // ── MFC ──────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("KERNEL32.dll", "", false)]
    [InlineData("MFC42.DLL", "", true)]
    [InlineData("mfc140u.dll", "", true)]
    [InlineData("mfcvalve.dll", "", false)]
    [InlineData("KERNEL32.dll", "AfxWnd42s\0", false)]
    [InlineData("KERNEL32.dll", "Do not use CCmdTarget or CWnd.\0", false)]
    [InlineData("KERNEL32.dll", "\0CWnd\0", false)]
    [InlineData("KERNEL32.dll", "\0CWnd\0\0CCmdTarget\0", true)] // Its own names for its classes,
    [InlineData("KERNEL32.dll", ".?AVCCmdTarget@@\0", true)] // and those of the compiler.
    public void Mfc_is_known_by_an_import_or_its_classes(string import, string data, bool isMfc)
    {
        PeImage.Read(TestPe.Create([import], extras: new TestPe.Extras { Data = System.Text.Encoding.ASCII.GetBytes(data) }))!.HasMfc.Should().Be(isMfc);
    }

    [Fact]
    public void Many_resources_with_the_same_data_do_not_become_much_text()
    {
        var watch = Stopwatch.StartNew();
        // One menu whose text has no end, and 60,000 names for it.
        var menu = new byte[200_000];
        Array.Fill(menu, (byte)'A', 4, menu.Length - 4);
        menu[4] = menu[5] = 0;
        var section = TestResources.Section(new TestResource(4, 1, menu));
        var at = section.Length;
        // The names are written once, behind the data.
        var names = new byte[16 + (60_000 * 8)];
        BitConverter.GetBytes((ushort)60_000).CopyTo(names, 14);
        for (var i = 0; i < 60_000; i++)
        {
            BitConverter.GetBytes(i + 1).CopyTo(names, 16 + (i * 8));
            section.AsSpan(24 + 20, 4).CopyTo(names.AsSpan(20 + (i * 8)));
        }
        BitConverter.GetBytes((uint)at | 0x80000000).CopyTo(section, 20);

        var resources = PeImage.Read(Image([.. section, .. names]))!.Resources;

        resources.IsCut.Should().BeTrue();
        resources.Menus.Sum(m => m.Text.Length).Should().BeLessThan(10_000_000);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(4));
    }

    [Fact]
    public void Any_changed_byte_gives_no_error()
    {
        var section = TestResources.Section([new(4, 101, Compiled.Menu), new(4, "VALVEMENU", Compiled.MenuEx), new(5, 102, Compiled.Dialog), new(5, 103, Compiled.DialogEx), new(9, 101, Compiled.Shortcuts), new(6, 7, Compiled.Strings), new(14, 1, [1])]);
        var all = Use(Image(section));
        all.Should().BeGreaterThan(40);
        for (var length = 0; length < section.Length; length += 7)
            Use(Image(section[..length]));
        foreach (var value in (byte[])[0, 0x7F, 0x80, 0xFF])
        {
            for (var at = 0; at < section.Length; at++)
            {
                var changed = (byte[])section.Clone();
                changed[at] = value;
                Use(Image(changed));
            }
        }
#pragma warning disable CA5394 // Nothing here is a secret.
        // The same numbers in each run, so that a failure can be repeated.
        var random = new Random(4711);
        for (var round = 0; round < 3000; round++)
        {
            var changed = (byte[])section.Clone();
            for (var n = random.Next(1, 20); n > 0; n--)
                changed[random.Next(changed.Length)] = (byte)random.Next(256);
            Use(Image(changed));
        }
#pragma warning restore CA5394

        static int Use(byte[] image)
        {
            var resources = PeImage.Read(image)!.Resources;
            return resources.Menus.Count + resources.Dialogs.Sum(d => 1 + d.Controls.Count) + resources.Shortcuts.Count + resources.Strings.Count;
        }
    }
}
