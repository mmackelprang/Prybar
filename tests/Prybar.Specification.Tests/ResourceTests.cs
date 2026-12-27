using System.Text;
using FluentAssertions;
using Prybar.Core.Models;
using Prybar.Export;
using Prybar.Native;
using Prybar.Specification.Documents;
using Prybar.Specification.Facts;
using Prybar.Tests.Probes;

namespace Prybar.Specification.Tests;

/// <summary>Menus, dialogs, shortcut keys and strings of the invented program ValvePanel.exe, from its resources to the documents.</summary>
public sealed class ResourceTests : IDisposable
{
    private const string Folder = "resources/ValvePanel/";

    private readonly ValvePanelProject _project = new();

    public void Dispose() => _project.Dispose();

    // ── The program ──────────────────────────────────────────────────────────

    private static TestResource Menu(string open = "&Open...\tCtrl+O") => new(4, 101, TestResources.Menu(
        new("&File", Items: [new(open, 40001), new("&Save", 40002, Flags: 1), new(""), new("&Loud", 40003, Flags: 8)]),
        new("&Help", Items: [new("&About", 5)])));

    private static TestResource Dialog(string title = "Valve settings") => new(5, 102, TestResources.Dialog(title,
        [new(0x82, "&Name:", 0xFFFF), new(0x81, "", 1001), new(0x80, "OK", 1, 0x50000001), new("ValveGauge", "Data", 1008), new(0x82, "", 0xFFFF, 0x50000007)], menu: 101));

    private static TestResource Shortcuts => new(9, 101, TestResources.Shortcuts((9, 'O', 40001), (1, 0x74, 40002)));

    private static TestPe.Extras With(params IReadOnlyList<TestResource> resources) => new() { Data = ValvePanelProject.Texts, Resources = TestResources.Section(resources) };

    private static TestPe.Extras All(string open = "&Open...\tCtrl+O", string closed = "Closed", string title = "Valve settings") =>
        With([Menu(open), Dialog(title), Shortcuts, .. TestResources.Strings(1033, (7, "Ready"), (102, "Valve %d is \"open\".\nLook."), (103, closed))]);

    private async Task<AppSpec> SpecAsync(TestPe.Extras extras)
    {
        _project.Write(extras: extras);
        return (await _project.ReadFactsAsync()).Changes.Spec;
    }

    private static IEnumerable<SpecFact> Of(AppSpec spec) => spec.Facts.Where(f => f.File.StartsWith("resources/", StringComparison.Ordinal));

    // ── Copies ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Each_kind_has_a_copy_with_one_item_in_a_line()
    {
        var files = await _project.CopyAsync(extras: All());

        files.Where(f => f.File.StartsWith("resources/", StringComparison.Ordinal)).Select(f => (f.File, f.Assembly)).Should().Equal(
            (Folder + "menus.txt", "ValvePanel"), (Folder + "dialogs.txt", "ValvePanel"), (Folder + "shortcuts.txt", "ValvePanel"), (Folder + "texts.txt", "ValvePanel"));
        files[^1].Should().Match<EvidenceFile>(f => f.BinarySha256 == files[0].BinarySha256 && f.OriginalSha256 == f.CopySha256 && f.ChangedLines.Count == 0);
        _project.TextOf(Folder + "menus.txt").Should().Be("""
            menu 101 (0x65): "&File", opens a menu
            menu 101 (0x65): "&File" > "&Open...\tCtrl+O", command 40001 (0x9c41)
            menu 101 (0x65): "&File" > "&Save", command 40002 (0x9c42), disabled
            menu 101 (0x65): "&File" > a line between commands
            menu 101 (0x65): "&File" > "&Loud", command 40003 (0x9c43), checked
            menu 101 (0x65): "&Help", opens a menu
            menu 101 (0x65): "&Help" > "&About", command 5

            """.ReplaceLineEndings("\n"));
        _project.TextOf(Folder + "dialogs.txt").Should().Be("""
            dialog 102 (0x66): title "Valve settings", menu 101 (0x65)
            dialog 102 (0x66): text "&Name:"
            dialog 102 (0x66): text box, number 1001 (0x3e9)
            dialog 102 (0x66): button "OK", number 1, default
            dialog 102 (0x66): control of the class ValveGauge "Data", number 1008 (0x3f0)
            dialog 102 (0x66): line or frame

            """.ReplaceLineEndings("\n"));
        _project.TextOf(Folder + "shortcuts.txt").Should().Be("shortcut keys 101 (0x65): Ctrl+O, command 40001 (0x9c41)\nshortcut keys 101 (0x65): F5, command 40002 (0x9c42)\n");
        _project.TextOf(Folder + "texts.txt").Should().Be("text 7: \"Ready\"\ntext 102 (0x66): \"Valve %d is \\\"open\\\".\\nLook.\"\ntext 103 (0x67): \"Closed\"\n");
        _project.TextOf(EvidenceCopies.IndexFile).Should().Contain("menus.txt, dialogs.txt, shortcuts.txt and texts.txt hold");
    }

    [Fact]
    public async Task A_program_without_resources_has_no_copies_of_them()
    {
        var files = await _project.CopyAsync();

        files.Should().NotContain(f => f.File.StartsWith("resources/", StringComparison.Ordinal));
        _project.TextOf(EvidenceCopies.IndexFile).Should().NotContain("resources/");
        (await SpecAsync(With([.. TestResources.Strings(1033, (1, "Ready"))]))).Notes.Should().NotContain(n => n.Contains("resources", StringComparison.Ordinal));
        Directory.EnumerateFiles(Path.Combine(_project.Evidence, Folder)).Select(Path.GetFileName).Should().Equal("texts.txt");
    }

    [Fact]
    public async Task Dotnet_program_has_no_copies_of_the_resources_of_its_libraries()
    {
        _project.Write([], change: b => b with { Kind = AppFileKind.DotNet, DebugFile = null }, library: [], libraryExtras: All());

        (await EvidenceCopies.WriteAsync(_project.Folder, (await NativeKnowledge.LoadAsync(Path.Combine(_project.Folder, "knowledge")))!, new TrafficRedactor([])))
            .Should().NotContain(f => f.File.StartsWith("resources/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Secrets_are_hidden_and_give_no_facts()
    {
        var dialog = TestResources.Dialog("Login", [new(0x81, "swordfish", 1002, 0x50000020), new(0x80, "OK", 1)]);

        var spec = await SpecAsync(With([new(5, 7, dialog), .. TestResources.Strings(1033, (1, "Server=valves;User Id=panel;Password=swordfish"), (2, "Ready"))]));

        _project.TextOf(Folder + "dialogs.txt").Should().Contain("dialog 7: text box \"[REDACTED]\", number 1002 (0x3ea), password\n").And.NotContain("swordfish");
        _project.TextOf(Folder + "texts.txt").Should().Contain("REDACTED").And.NotContain("swordfish").And.EndWith("\ntext 2: \"Ready\"\n");
        (await EvidenceCopies.ReadIndexAsync(_project.Store.Folder)).Single(f => f.File == Folder + "dialogs.txt").ChangedLines.Should().Equal(2);
        Of(spec).Select(f => f.Value).Should().BeEquivalentTo("title \"Login\"", "button \"OK\", number 1", "\"Ready\"");
        spec.Notes.Should().Contain(Folder + "dialogs.txt: 1 fact was left out, because a value in its lines is hidden.");
    }

    [Fact]
    public async Task A_text_that_the_code_uses_as_a_password_is_hidden_here_too()
    {
        var login = ValvePanelProject.Unnamed with { Pseudocode = "\nvoid FUN_00402000(void)\n\n{\n  InternetConnectA(h,\"server\",0x15,\"panel\",\"swordfish\",1,0,0);\n  return;\n}\n" };

        await _project.CopyAsync([login], With([.. TestResources.Strings(1033, (1, "swordfish"), (2, "Ready"), (3, "Sign in with swordfish."))]));

        _project.TextOf(Folder + "texts.txt").Should().Be("text 1: \"[REDACTED]\"\ntext 2: \"Ready\"\ntext 3: \"Sign in with [REDACTED].\"\n");
    }

    /// <summary>What the style means for another class is not known, so nothing is said about a password.</summary>
    [Fact]
    public async Task Text_of_a_password_box_with_a_class_of_its_own_is_hidden()
    {
        await _project.CopyAsync(extras: With([new(5, 7, TestResources.Dialog("Login", [new("ValveEdit", "swordfish", 1002, 0x50000020), new("ValveEdit", "Ready", 1003, 0x50000000), new("ValveKnob", "Open", 1004, 0x50000020)]))]));

        _project.TextOf(Folder + "dialogs.txt").Should().NotContain("swordfish").And.NotContain("password").And.Contain("[REDACTED]").And.Contain("Ready").And.Contain("Open");
    }

    [Fact]
    public async Task Names_and_texts_cannot_begin_another_line()
    {
        await _project.CopyAsync(extras: With(new(4, "A: \"B\"\nmenu 1", TestResources.Menu(new TestMenu("x\r\ny\u202e\0", 1))), new(4, "VALVEMENU", TestResources.Menu(new TestMenu("z", 1)))));

        _project.TextOf(Folder + "menus.txt").Should().Be("menu \"A: \\\"B\\\"\\nmenu 1\": \"x\\r\\ny\\u{202e}\", command 1\nmenu VALVEMENU: \"z\", command 1\n");
    }

    [Fact]
    public async Task Languages_are_named_when_there_are_several()
    {
        var spec = await SpecAsync(With([.. TestResources.Strings(1033, (1, "Open"), (2, "Closed")), .. TestResources.Strings(1031, (2, "Geschlossen")), .. TestResources.Strings(0, (3, "?"))]));

        _project.TextOf(Folder + "texts.txt").Should().Be("text 1 in en-US: \"Open\"\ntext 2 in en-US: \"Closed\"\ntext 2 in de-DE: \"Geschlossen\"\ntext 3 in no language: \"?\"\n");
        // With one more language, the facts in the first one stay the same.
        Of(spec).Select(f => f.Subject).Should().Equal("text 1", "text 2", "text 2 in de-DE", "text 3 in no language");
    }

    // ── Facts ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Each_item_is_a_fact_that_names_its_number()
    {
        var spec = await SpecAsync(All());

        Of(spec).Should().OnlyContain(f => f.Kind == FactKind.Text && f.Evidence == EvidenceKind.Observation && f.Limitations.Count == 1);
        Of(spec).Select(f => (f.Subject, f.Value)).Should().Equal(
            ("dialog 102 (0x66)", "title \"Valve settings\", menu 101 (0x65)"), ("dialog 102 (0x66)", "text \"&Name:\""), ("dialog 102 (0x66)", "text box, number 1001 (0x3e9)"),
            ("dialog 102 (0x66)", "button \"OK\", number 1, default"), ("dialog 102 (0x66)", "control of the class ValveGauge \"Data\", number 1008 (0x3f0)"),
            ("menu 101 (0x65)", "\"&File\", opens a menu"), ("menu 101 (0x65)", "\"&File\" > \"&Open...\\tCtrl+O\", command 40001 (0x9c41)"), ("menu 101 (0x65)", "\"&File\" > \"&Save\", command 40002 (0x9c42), disabled"),
            ("menu 101 (0x65)", "\"&File\" > \"&Loud\", command 40003 (0x9c43), checked"), ("menu 101 (0x65)", "\"&Help\", opens a menu"), ("menu 101 (0x65)", "\"&Help\" > \"&About\", command 5"),
            ("shortcut keys 101 (0x65)", "Ctrl+O, command 40001 (0x9c41)"), ("shortcut keys 101 (0x65)", "F5, command 40002 (0x9c42)"),
            ("text 7", "\"Ready\""), ("text 102 (0x66)", "\"Valve %d is \\\"open\\\".\\nLook.\""), ("text 103 (0x67)", "\"Closed\""));
        (await SpecCheck.RunAsync(spec, new OwnerAnswers(), _project.Store.Folder)).Should().NotContain(p => p.IsError && p.Id != "entries");
    }

    [Fact]
    public async Task A_specification_from_before_keeps_its_facts_and_ids()
    {
        var before = await SpecAsync(With());
        var after = await SpecAsync(All());

        after.Facts.Except(Of(after)).Select(f => (f.Id, f.Kind, f.Subject, f.Value)).Should().Equal(before.Facts.Select(f => (f.Id, f.Kind, f.Subject, f.Value)));
        after.Retired.Should().BeEmpty();
    }

    [Fact]
    public async Task A_library_has_a_folder_and_facts_of_its_own()
    {
        _project.Write(library: [ValvePanelProject.Main], extras: All(), libraryExtras: With([.. TestResources.Strings(1033, (1, "Io"))]));

        var spec = (await _project.ReadFactsAsync()).Changes.Spec;

        Of(spec).Where(f => f.File == "resources/ValveIo/texts.txt").Select(f => (f.Subject, f.Value)).Should().Equal(("ValveIo: text 1", "\"Io\""));
    }

    [Fact]
    public async Task Very_many_texts_have_a_limit_with_a_note()
    {
        var spec = await SpecAsync(With([Menu(), .. TestResources.Strings(1033, [.. Enumerable.Range(1, 700).Select(n => (n, $"Valve {n}"))])]));

        Of(spec).Count(f => f.Subject.StartsWith("text", StringComparison.Ordinal)).Should().Be(500);
        Of(spec).Should().Contain(f => f.Subject.StartsWith("menu", StringComparison.Ordinal));
        _project.TextOf(Folder + "texts.txt").Split('\n').Should().HaveCount(701);
        spec.Notes.Should().Contain(Folder + "texts.txt: 200 more lines are not facts, because there are 500 at most for each file.");
    }

    [Fact]
    public async Task With_very_many_texts_a_changed_one_comes_before_a_new_one()
    {
        (int, string)[] first = [.. Enumerable.Range(1000, 500).Select(n => (n, $"Valve {n}"))];
        await SpecAsync(With([.. TestResources.Strings(1033, first)]));

        var after = await SpecAsync(With([.. TestResources.Strings(1033, [.. Enumerable.Range(1, 300).Select(n => (n, $"New {n}")), .. first[..^20], .. first[^20..^10].Select(t => (t.Item1, "Changed"))])]));

        Of(after).Count(f => f.Value == "\"Changed\"").Should().Be(10);
        Of(after).Count(f => f.Value.StartsWith("\"New", StringComparison.Ordinal)).Should().Be(10);
        Of(after).Should().HaveCount(500);
    }

    [Fact]
    public async Task With_very_many_texts_those_that_were_facts_before_stay_facts()
    {
        (int, string)[] first = [.. Enumerable.Range(1000, 500).Select(n => (n, $"Valve {n}"))];
        var before = await SpecAsync(With([.. TestResources.Strings(1033, first)]));

        var after = await SpecAsync(With([.. TestResources.Strings(1033, [.. Enumerable.Range(1, 300).Select(n => (n, $"New {n}")), .. first.Skip(10)])]));

        Of(after).Select(f => f.Id).Should().Contain(Of(before).Skip(10).Select(f => f.Id)).And.HaveCount(500);
        Of(after).Where(f => f.Value.StartsWith("\"New", StringComparison.Ordinal)).Select(f => f.Value).Should().Equal(Enumerable.Range(1, 10).Select(n => $"\"New {n}\""));
        after.Notes.Should().Contain(Folder + "texts.txt: 290 more lines are not facts, because there are 500 at most for each file.");
    }

    [Fact]
    public async Task Lines_that_say_the_same_count_once_for_the_limit()
    {
        var gauges = Enumerable.Repeat(new TestControl(0x82, "bar", 0xFFFF), 600);

        var spec = await SpecAsync(With(new TestResource(5, 7, TestResources.Dialog("Valves", [.. gauges, new(0x80, "OK", 1)]))));

        Of(spec).Select(f => f.Value).Should().BeEquivalentTo("title \"Valves\"", "text \"bar\"", "button \"OK\", number 1");
        spec.Notes.Should().NotContain(n => n.Contains("not facts", StringComparison.Ordinal));
    }

    [Fact]
    public async Task What_can_come_from_a_library_of_Microsoft_says_so()
    {
        const string Remark = "It has a number that MFC, a library of Microsoft, uses for its own texts; it can come from MFC.";
        var resources = TestResources.Strings(1033, (1, "Ready"), (0xF000, "Open"), (0xF001, "Save As")).ToList();
        resources.Add(new(5, 0x7801, TestResources.Dialog("New", [new(0x80, "OK", 1)])));
        TestPe.Extras Program(string text) => With(resources) with { Data = [.. ValvePanelProject.Texts, .. Encoding.ASCII.GetBytes(text)] };

        var before = await SpecAsync(Program("AfxWnd42\0"));
        Of(before).Should().HaveCount(5).And.OnlyContain(f => !f.Limitations.Contains(Remark));
        await _project.Store.SaveAsync(before with { Entries = [SpecFolder.Entry("REQ-1", EntryKind.Requirement, Certainty.Observed, Of(before).Single(f => f.Value == "\"Open\"").Id)] });

        _project.Write(extras: Program(".?AVCCmdTarget@@\0"));
        var result = await _project.ReadFactsAsync();

        var spec = result.Changes.Spec;
        Of(spec).Select(f => (f.Id, f.Subject, f.Value)).Should().Equal(Of(before).Select(f => (f.Id, f.Subject, f.Value)));
        Of(spec).Where(f => f.Limitations.Contains(Remark)).Select(f => f.Value).Should().Equal("title \"New\"", "button \"OK\", number 1", "\"Open\"", "\"Save As\"");
        spec.Notes.Should().Contain(Folder + "texts.txt: 2 lines have a number that MFC, a library of Microsoft, uses for its own texts, so they can come from MFC.");
        _project.TextOf(Folder + "texts.txt").Should().Be("text 1: \"Ready\"\ntext 61440 (0xf000): \"Open\"\ntext 61441 (0xf001): \"Save As\"\n");
        (result.Review.Count, result.LastBuild?.Changed.Count ?? 0).Should().Be((0, 0));
    }

    // ── Languages ────────────────────────────────────────────────────────────

    private static readonly (int, string)[] English = [(1, "Open"), (2, "Closed"), (3, "OK")];
    private static readonly (int, string)[] German = [(1, "Offen"), (2, "Zu"), (3, "OK")];

    private static TestPe.Extras In(params (ushort Language, (int, string)[] Texts)[] languages) => With([.. languages.SelectMany(l => TestResources.Strings(l.Language, l.Texts))]);

    private static IEnumerable<(string, string)> Named(AppSpec spec) => Of(spec).Select(f => (f.Subject, f.Value));

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // The index does not tell the language, so the lines have to.
    public async Task A_whole_translation_changes_no_fact(bool isIndexChanged)
    {
        var before = await SpecAsync(In((1033, English)));
        if (isIndexChanged)
            await File.AppendAllTextAsync(Path.Combine(_project.Evidence, EvidenceCopies.IndexFile), "\n");

        _project.Write(extras: In((1031, [.. German, (4, "Neu"), (5, "Alt")]), (1033, English)));
        var result = await _project.ReadFactsAsync();

        result.Changes.Gone.Should().BeEmpty();
        Of(result.Changes.Spec).Where(f => Of(before).Any(o => o.Id == f.Id)).Select(f => (f.Id, f.Subject, f.Value)).Should().BeEquivalentTo(Of(before).Select(f => (f.Id, f.Subject, f.Value)));
        Named(result.Changes.Spec).Where(f => f.Item1.EndsWith(" in de-DE", StringComparison.Ordinal)).Should().HaveCount(5);
        if (!isIndexChanged)
            (result.LastBuild!.Changed.Count, result.LastBuild.Removed.Count, result.LastBuild.Added.Count).Should().Be((0, 0, 5));
        // And it stays so in the next run, in which more lines are German.
        (await _project.ReadFactsAsync()).Changes.Gone.Should().BeEmpty();
    }

    [Fact]
    public async Task The_language_of_a_new_specification_has_a_fixed_rule()
    {
        Named(await SpecAsync(In((1031, German), (1033, English)))).Should().Contain([("text 1", "\"Open\""), ("text 1 in de-DE", "\"Offen\"")]);
    }

    [Fact]
    public async Task With_as_many_lines_and_no_English_the_alphabet_decides()
    {
        Named(await SpecAsync(In((1036, English), (1031, German)))).Should().Contain([("text 1", "\"Offen\""), ("text 1 in fr-FR", "\"Open\"")]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_id_never_stands_for_another_language(bool hadBoth)
    {
        var before = await SpecAsync(hadBoth ? In((1033, English), (1031, German)) : In((1033, English)));

        _project.Write(extras: In((1031, German)));
        var result = await _project.ReadFactsAsync();

        // Both languages say "OK".
        result.Changes.Gone.Select(f => f.Subject).Should().BeEquivalentTo("text 1", "text 2", "text 3");
        Named(result.Changes.Spec).Should().BeEquivalentTo([("text 1 in de-DE", "\"Offen\""), ("text 2 in de-DE", "\"Zu\""), ("text 3 in de-DE", "\"OK\"")]);
        _project.TextOf(Folder + "texts.txt").Should().StartWith("text 1: \"Offen\"\n");
        result.LastBuild!.Removed.Should().Equal("text 1", "text 2", "text 3");
        Of(before).Where(f => f.Subject.EndsWith("de-DE", StringComparison.Ordinal)).Select(f => f.Id).Should().BeSubsetOf(Of(result.Changes.Spec).Select(f => f.Id));

        // When English comes back, it is named, because nobody knows any more that it was the first.
        _project.Write(extras: In((1033, English), (1031, German)));
        (await _project.ReadFactsAsync()).Changes.Gone.Should().BeEmpty();
    }

    // ── Notes ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task What_was_not_read_is_named()
    {
        byte[] data = [1];
        var many = Enumerable.Range(201, 12).Select(n => new TestResource(2, n, data));

        var spec = await SpecAsync(With([new(14, 105, data), new(3, 1, data), new("SOUND", "OPEN", data), new(10, 300, data), new(24, 1, data), new(4, 101, [9, 0, 0, 0]), .. many, .. TestResources.Strings(1033, (1, new string('x', 5000)))]));

        spec.Notes.Should().Contain([
            "The resources also hold what Prybar does not read: icons: 1 (105); of the type SOUND: 1 (OPEN); data of its own: 1 (300); pictures: 12 (201, 202, 203, 204, 205, 206, 207, 208, 209, 210 and 2 more).",
            "A part of these resources is damaged, so something can be missing: menu 101 (0x65).",
            "1 text in the resources is longer than 4000 characters and was cut there."]);
    }

    [Fact]
    public async Task Names_that_are_cut_are_counted()
    {
        var menu = TestResources.Menu(new TestMenu("&Open", 1));

        (await SpecAsync(With(new(4, new string('N', 300), menu), new(4, "VALVEMENU", menu)))).Notes.Should().Contain("1 name in the resources is longer than 200 characters and was cut there.");
        (await SpecAsync(With(new(4, new string('N', 300), menu), new("T" + new string('N', 300), 1, menu)))).Notes.Should().Contain("2 names in the resources are longer than 200 characters and were cut there.");
    }

    [Fact]
    public async Task A_dialog_names_the_class_of_its_window()
    {
        await _project.CopyAsync(extras: With(new(5, 1, TestResources.Dialog("Valves", [], menu: 101, window: "ValveWindow")), new(5, 2, TestResources.Dialog("", [], window: "Valve window")), new(5, 3, TestResources.Dialog("", [], window: 0x8002))));

        _project.TextOf(Folder + "dialogs.txt").Should().Be("dialog 1: title \"Valves\", menu 101 (0x65), window of the class ValveWindow\ndialog 2: no title, window of the class \"Valve window\"\ndialog 3: no title, window of the class 32770 (0x8002)\n");
    }

    [Fact]
    public async Task A_list_that_is_damaged_or_too_long_has_a_note()
    {
        var section = TestResources.Section(Menu());
        section[14] = 200;
        (await SpecAsync(new TestPe.Extras { Resources = section })).Notes.Should().Contain("The list of the resources is damaged, so some can be missing.");
        Of(await SpecAsync(With([.. TestResources.Strings(1033, [.. Enumerable.Range(0, 30_000).Select(n => (n, $"Valve {n} of the panel is open: {n * 7}"))])]))).Should().HaveCount(500);
        (await _project.Store.LoadAsync())!.Notes.Should().Contain("The resources hold more than Prybar reads, so some menus, dialogs, shortcut keys or texts are missing.");
    }

    [Fact]
    public async Task Without_the_program_file_a_note_says_so()
    {
        _project.Write(extras: All(), change: b => b with { Sha256 = "other" });

        (await _project.ReadFactsAsync()).Changes.Spec.Notes.Should().Contain("The menus, dialogs, shortcut keys and texts in the resources were not read, because the program file is missing in the project, was changed, or is damaged.");
    }

    // ── A new build ──────────────────────────────────────────────────────────

    [Fact]
    public async Task A_changed_text_is_found_in_a_new_build()
    {
        var spec = await SpecAsync(All());
        var (open, closed, ready) = (spec.Facts.Single(f => f.Value.Contains("&Open", StringComparison.Ordinal)), spec.Facts.Single(f => f.Value == "\"Closed\""), spec.Facts.Single(f => f.Value == "\"Ready\"" && f.File.StartsWith("resources/", StringComparison.Ordinal)));
        await _project.Store.SaveAsync(spec with { Entries = [SpecFolder.Entry("REQ-1", EntryKind.Requirement, Certainty.Observed, open.Id), SpecFolder.Entry("REQ-2", EntryKind.Requirement, Certainty.Observed, closed.Id), SpecFolder.Entry("REQ-3", EntryKind.Requirement, Certainty.Observed, ready.Id)] });

        _project.Write(extras: With([Menu("&Load...\tCtrl+L"), Shortcuts, .. TestResources.Strings(1033, (7, "Ready"), (102, "Valve %d is \"open\".\nLook."), (103, "Shut"), (104, "New"))]));
        var result = await _project.ReadFactsAsync();

        result.IsNewBuild.Should().BeTrue();
        result.LastBuild!.ChangedResources.Should().Equal("menu 101 (0x65)", "text 103 (0x67)");
        result.LastBuild.Changed.Should().Equal("menu 101 (0x65)", "text 103 (0x67)");
        result.LastBuild.Added.Should().Equal("text 104 (0x68)");
        result.LastBuild.Removed.Should().Equal("dialog 102 (0x66)");
        result.LastBuild.IsNotCompared.Should().BeFalse();
        result.Review.Select(r => (r.Id, string.Join(",", r.Members))).Should().Equal(("REQ-1", "menu 101 (0x65)"), ("REQ-2", "text 103 (0x67)"));
        result.Changes.Spec.Facts.Should().Contain(f => f.Id == ready.Id).And.NotContain(f => f.Id == open.Id || f.Id == closed.Id);
    }

    [Fact]
    public async Task A_line_that_only_begins_as_before_is_changed()
    {
        TestPe.Extras Title(int? menu, string end = "") => With(new TestResource(5, 102, TestResources.Dialog("Valves", [], menu: menu)), TestResources.Strings(1033, (1, new string('x', 3000) + end)).Single());
        var spec = await SpecAsync(Title(null));
        await _project.Store.SaveAsync(spec with { Entries = [SpecFolder.Entry("REQ-1", EntryKind.Requirement, Certainty.Observed, Of(spec).First().Id), SpecFolder.Entry("REQ-2", EntryKind.Requirement, Certainty.Observed, Of(spec).Last().Id)] });

        _project.Write(extras: Title(101));
        var result = await _project.ReadFactsAsync();
        result.Review.Select(r => r.Id).Should().Equal("REQ-1");

        // Of a very long line, the quote is only the beginning.
        _project.Write(extras: Title(101, "y"));
        (await _project.ReadFactsAsync()).Review.Select(r => r.Id).Should().Equal("REQ-1", "REQ-2");
    }

    [Fact]
    public async Task What_changed_behind_an_entry_is_named_as_what_it_is()
    {
        var spec = await SpecAsync(All());
        var (open, closed, code) = (spec.Facts.Single(f => f.Value.Contains("&Open", StringComparison.Ordinal)), spec.Facts.Single(f => f.Value == "\"Closed\""), spec.Facts.First(f => f.File.StartsWith("pseudocode/", StringComparison.Ordinal)));
        await _project.Store.SaveAsync(spec with { Entries = [
            SpecFolder.Entry("REQ-1", EntryKind.Requirement, Certainty.Observed, open.Id), SpecFolder.Entry("REQ-2", EntryKind.Requirement, Certainty.Observed, closed.Id),
            SpecFolder.Entry("REQ-3", EntryKind.Requirement, Certainty.FromCode, code.Id), SpecFolder.Entry("REQ-4", EntryKind.Requirement, Certainty.FromCode, open.Id, code.Id)] });
        await OwnerRun.DecideAsync(_project.Folder, "REQ-1", RebuildDecision.Keep, null, TimeSpan.Zero);
        var functions = _project.Write(extras: All()).Binaries[0].Functions.Select(f => f with { Pseudocode = f.Pseudocode?.Replace("{\n", "{\n  Beep(1,2);\n", StringComparison.Ordinal) }).ToList();
        _project.Write(functions, All("&Load..."));
        var result = await _project.ReadFactsAsync();
        spec = result.Changes.Spec;

        var reviews = result.Review.ToDictionary(r => r.Id);
        reviews.Keys.Should().BeEquivalentTo("REQ-1", "REQ-3", "REQ-4");
        EntryReviews.Describe(reviews["REQ-1"], "", m => m).Should().Be("What it describes changed in the program: menu 101 (0x65).");
        EntryReviews.Describe(reviews["REQ-1"], "since your decision", m => m).Should().StartWith("What it describes changed in the program since your decision: ");
        EntryReviews.Describe(reviews["REQ-3"], "", m => m).Should().StartWith("The code behind it changed: ");
        EntryReviews.Describe(reviews["REQ-4"], "", m => m).Should().StartWith("The code, menus or texts behind it changed: ").And.Contain("menu 101 (0x65)");
        (EntryReviews.BehindOf([reviews["REQ-1"]]), EntryReviews.BehindOf([reviews["REQ-3"]]), EntryReviews.BehindOf([reviews["REQ-4"]]), EntryReviews.BehindOf([reviews["REQ-1"], reviews["REQ-3"]]), EntryReviews.BehindOf([]))
            .Should().Be((ChangedBehind.Resources, ChangedBehind.Code, ChangedBehind.Both, ChangedBehind.Both, ChangedBehind.Code));

        var problems = await SpecCheck.RunAsync(spec, await _project.Store.LoadAnswersAsync(), _project.Store.Folder);
        string Warning(string id) => problems.Single(p => p.Id == id && p.Message.StartsWith("it may no longer be true", StringComparison.Ordinal)).Message;
        Warning("REQ-1").Should().Be("it may no longer be true. What it describes changed in the program: menu 101 (0x65). Compare it with the lines in spec/evidence/resources, and send it again in a draft for `prybar spec apply`, also when it did not change.");
        Warning("REQ-3").Should().Contain(" Compare it with the code, and send it again ");
        Warning("REQ-4").Should().Contain(" Compare it with the code and with the lines in spec/evidence/resources, and send it again ");
        problems.Should().Contain(p => p.Id == "REQ-1" && p.Message.Contains("Compare the text with the program first.", StringComparison.Ordinal));

        var decided = await OwnerRun.DecideAsync(_project.Folder, "REQ-1", RebuildDecision.Keep, null, TimeSpan.Zero);
        (decided.IsNotCompared, decided.Behind).Should().Be((true, ChangedBehind.Resources));
        (await OwnerRun.QuestionsAsync(_project.Folder)).Behind.Should().Be(ChangedBehind.Resources);

        var knowledge = (await NativeKnowledge.LoadAsync(Path.Combine(_project.Folder, "knowledge")))!;
        var prd = SpecDocuments.Generate(new DocumentInput("Valves", spec, EffectiveSpec.Build(spec, new OwnerAnswers()), knowledge), new TrafficRedactor([])).Single(d => d.Name == "prd.md").Content;
        prd.Should().Contain("**This may no longer be true.** What it describes changed in the program: `menu 101 (0x65)`. This statement was not yet compared with the changed program.")
            .And.Contain("This statement was not yet compared with the changed code.");

        // A later build that changes something else does not forget what the first one was.
        _project.Write(functions, All("&Load...", "Shut"));
        var later = (await _project.ReadFactsAsync()).Review.ToDictionary(r => r.Id);
        (EntryReviews.BehindOf([later["REQ-1"]]), EntryReviews.BehindOf([later["REQ-2"]]), EntryReviews.BehindOf([later["REQ-4"]])).Should().Be((ChangedBehind.Resources, ChangedBehind.Resources, ChangedBehind.Both));
    }

    [Fact]
    public async Task Evidence_of_an_earlier_Prybar_does_not_make_every_text_new()
    {
        await SpecAsync(With());
        _project.Write(extras: All());

        var result = await _project.ReadFactsAsync();

        (result.LastBuild!.Added.Count, result.LastBuild.Changed.Count, result.LastBuild.ChangedResources).Should().Be((0, 0, null));
    }

    [Fact]
    public async Task A_new_build_that_cannot_be_read_or_compared_is_not_called_changed()
    {
        await SpecAsync(All());
        _project.Write(extras: All(closed: "Shut"), change: b => b with { Sha256 = "other" });
        var unread = await _project.ReadFactsAsync();
        (unread.LastBuild!.IsNotCompared, unread.LastBuild.Removed.Count).Should().Be((true, 0));

        await SpecAsync(All());
        await File.AppendAllTextAsync(Path.Combine(_project.Evidence, Folder, "texts.txt"), "text 1: \"x\"\n");
        _project.Write(extras: All(closed: "Shut"));
        var edited = await _project.ReadFactsAsync();
        (edited.LastBuild!.IsNotCompared, edited.LastBuild.Changed.Count).Should().Be((true, 0));
    }

    [Fact]
    public async Task A_library_that_is_new_or_gone_is_named_once()
    {
        _project.Write(extras: All());
        await _project.ReadFactsAsync();
        _project.Write(extras: All(closed: "Shut"), library: [ValvePanelProject.Main], libraryExtras: With([Menu("&Io")]));
        (await _project.ReadFactsAsync()).LastBuild!.Added.Should().Contain("all menus, dialogs, shortcut keys and texts of ValveIo").And.NotContain(a => a.StartsWith("menu", StringComparison.Ordinal));
        _project.Write(extras: All());
        (await _project.ReadFactsAsync(acceptMissing: true)).LastBuild!.Removed.Should().Contain("all menus, dialogs, shortcut keys and texts of ValveIo");
    }

    // ── Agents ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_agent_can_quote_a_line()
    {
        _project.Write(extras: All());
        await _project.ReadFactsAsync();
        var file = new CitedFile((await EvidenceCopies.ReadIndexAsync(_project.Store.Folder)).Single(f => f.File == Folder + "menus.txt"), _project.TextOf(Folder + "menus.txt"));

        file.Place(SpecFolder.Fact("F-1", FactKind.Code, "menu 101 (0x65): \"&File\" > \"&Save\", command 40002 (0x9c42), disabled", 3, Folder + "menus.txt")).Problem.Should().BeEmpty();
    }

    [Fact]
    public async Task The_words_of_a_menu_can_be_observed()
    {
        var open = (await SpecAsync(All())).Facts.Single(f => f.Value.Contains("&Open", StringComparison.Ordinal));
        var draft = Path.Combine(_project.Folder, "draft.json");
        await File.WriteAllTextAsync(draft, $$"""
            { "facts": [], "entries": [
              { "id": "new:menu", "kind": "feature", "title": "Menu", "text": "It has a menu.", "certainty": "fromCode", "basedOn": ["{{open.Id}}"] },
              { "id": "new:open", "kind": "requirement", "feature": "new:menu", "title": "Open", "text": "The menu File has the command Open.", "certainty": "observed", "basedOn": ["{{open.Id}}"] } ] }
            """);

        (await DraftRun.ApplyAsync(_project.Folder, draft, new TrafficRedactor([]), TimeSpan.Zero)).Problems.Should().BeEmpty();
    }

    // ── Documents ────────────────────────────────────────────────────────────

    private async Task<Dictionary<string, string>> DocumentsAsync(TestPe.Extras extras)
    {
        var spec = await SpecAsync(extras);
        var knowledge = (await NativeKnowledge.LoadAsync(Path.Combine(_project.Folder, "knowledge")))!;
        return SpecDocuments.Generate(new DocumentInput("Valves", spec, EffectiveSpec.Build(spec, new OwnerAnswers()), knowledge), new TrafficRedactor([])).ToDictionary(d => d.Name, d => d.Content);
    }

    [Fact]
    public async Task The_design_lists_them_and_the_prd_counts_them()
    {
        var documents = await DocumentsAsync(All());

        var design = documents["design.md"].Split("\n## Menus, dialogs and shortcut keys\n")[1].Split("\n## ")[0];
        design.Should().Contain("### Menus").And.Contain("- `menu 101 (0x65)`\n").And.Contain("`\"&File\" > \"&Open...\\tCtrl+O\", command 40001 (0x9c41)`")
            .And.Contain("### Dialogs").And.Contain("`button \"OK\", number 1, default`").And.Contain("### Shortcut keys").And.Contain("`Ctrl+O, command 40001 (0x9c41)`").And.Contain("### Texts").And.Contain("`\"Closed\"`");
        documents["design.md"].Should().NotContain("Other texts in its code");
        documents["prd.md"].Should().Contain("1 menu, 1 dialog, 2 shortcut keys and 3 texts").And.Contain("`design.md` lists them").And.NotContain("Open...");
    }

    [Fact]
    public async Task The_design_keeps_the_lines_between_the_commands_of_a_menu()
    {
        var spec = await SpecAsync(All());
        var knowledge = (await NativeKnowledge.LoadAsync(Path.Combine(_project.Folder, "knowledge")))!;
        var menus = _project.TextOf("resources/ValvePanel/menus.txt").Split('\n');
        var line = Array.FindIndex(menus, l => l.EndsWith("a line between commands", StringComparison.Ordinal)) + 1;
        line.Should().BePositive();

        var separators = await EvidenceCopies.MenuSeparatorsAsync(_project.Store.Folder, spec.EvidenceSha256);

        separators.Should().ContainSingle().Which.Should().Be(new MenuSeparator("resources/ValvePanel/menus.txt", line, menus[line - 1].Split(": ", 2)[1]));
        var design = SpecDocuments.Generate(new DocumentInput("Valves", spec, EffectiveSpec.Build(spec, new OwnerAnswers()), knowledge) { MenuSeparators = separators }, new TrafficRedactor([])).Single(d => d.Name == "design.md").Content;
        var shown = design.Split("### Menus\n")[1].Split("### ")[0].Split('\n').Where(l => l.StartsWith("  - ", StringComparison.Ordinal)).ToList();
        shown.FindIndex(l => l == $"  - `{separators[0].Value}`").Should().BeInRange(1, shown.Count - 2);
    }

    [Fact]
    public async Task Without_them_the_documents_say_so()
    {
        var documents = await DocumentsAsync(With());

        documents["design.md"].Should().Contain("No menus, dialogs, shortcut keys or texts of its resources are among the facts.");
        documents["prd.md"].Should().NotContain("shortcut keys and");
        foreach (var name in (string[])["design.md", "prd.md", "test-plan.md"])
            documents[name].Should().Contain("- pictures, icons and other data in the resources of the files\n");
    }
}
