using System.Text;
using FluentAssertions;
using Prybar.Native.DotNet;
using Prybar.Tests.Probes;

namespace Prybar.Native.Tests;

/// <summary>All programs, paths and texts here are invented.</summary>
public sealed class PeImageTests
{
    private static PeImage Read(TestPe.Extras extras, bool is64Bit = false) => PeImage.Read(TestPe.Create(["KERNEL32.dll"], is64Bit: is64Bit, extras: extras))!;

    private static string? TextOf(byte[] data, int at = 0) => Read(new TestPe.Extras { Data = [.. data, 0, 0, 0, 0] }).TextAt(TestPe.DataAddress + (ulong)at);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_range_begins_at_the_base_and_ends_behind_the_program(bool is64Bit)
    {
        var image = Read(new TestPe.Extras(), is64Bit);

        (image.First, image.Last).Should().Be((0x400000UL, 0x410000UL));
        image.Build.Processor.Should().Be(is64Bit ? "x64" : "x86");
    }

    [Theory]
    [InlineData("ready\r\n\tgo")]
    [InlineData("four")]
    [InlineData("a \"quote\" \\ */")]
    public void A_text_is_read_in_both_forms(string text)
    {
        TextOf(Encoding.ASCII.GetBytes(text)).Should().Be(text);
        TextOf(Encoding.Unicode.GetBytes(text)).Should().Be(text);
    }

    [Fact]
    public void A_text_in_other_letters_is_only_read_with_two_bytes_for_each()
    {
        TextOf(Encoding.Unicode.GetBytes("Ventil geöffnet")).Should().Be("Ventil geöffnet");
        TextOf(Encoding.Unicode.GetBytes("Клапан открыт")).Should().Be("Клапан открыт");
        TextOf(Encoding.Unicode.GetBytes("バルブ開")).Should().Be("バルブ開");
        TextOf(Encoding.Latin1.GetBytes("geöffnet")).Should().BeNull();
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData("ab\u0007cd")]
    [InlineData("ab\u001bcd")]
    public void What_is_short_or_not_printable_is_no_text(string text)
    {
        TextOf(Encoding.ASCII.GetBytes(text)).Should().BeNull();
        TextOf(Encoding.Unicode.GetBytes(text)).Should().BeNull();
    }

    [Fact]
    public void A_text_has_at_most_4000_characters_and_an_end()
    {
        TextOf(Encoding.ASCII.GetBytes(new string('x', 4000))).Should().HaveLength(4000);
        TextOf(Encoding.ASCII.GetBytes(new string('x', 4001))).Should().BeNull();
        TextOf(Encoding.Unicode.GetBytes(new string('x', 4000))).Should().HaveLength(4000);
        TextOf(Encoding.Unicode.GetBytes(new string('x', 4001))).Should().BeNull();
        Read(new TestPe.Extras { Data = "valve"u8.ToArray() }).TextAt(TestPe.DataAddress).Should().BeNull("the section ends before the text does");
    }

    [Theory]
    [InlineData("8BFF558BEC518D45FC")]
    [InlineData("8BFF558BEC83EC10535657")]
    [InlineData("558BEC83EC2453568B7508")]
    [InlineData("8BFF568BF15756")]
    [InlineData("48895C2408574883EC20")]
    [InlineData("4055534883EC284C8D")]
    [InlineData("6A1468A0B44000E8")]
    public void The_first_bytes_of_a_function_are_no_text(string code) => TextOf([.. Convert.FromHexString(code), 0, 0]).Should().BeNull();

    [Theory]
    [InlineData("Datei kann nicht geöffnet werden: ß")]
    [InlineData("Nie można otworzyć pliku")]
    [InlineData("Không thể mở tệp")]
    [InlineData("Не удалось открыть файл «%s»")]
    [InlineData("Δεν είναι δυνατό")]
    [InlineData("לא ניתן לפתוח")]
    [InlineData("تعذر فتح الملف")]
    [InlineData("ไม่สามารถเปิดไฟล์")]
    [InlineData("फ़ाइल नहीं खुली")]
    [InlineData("ファイルを開けません。")]
    [InlineData("無法開啟檔案 %s")]
    [InlineData("无法打开文件")]
    [InlineData("파일을 열 수 없습니다")]
    [InlineData("Saved ✓ → 20 °C")]
    public void A_text_in_another_language_is_read(string text) => TextOf(Encoding.Unicode.GetBytes(text)).Should().Be(text);

    [Theory]
    [InlineData("Клαπаν")]
    [InlineData("פתחفتح")]
    [InlineData("譕凬譑ᑕ")]
    public void Letters_that_no_language_has_together_are_no_text(string text) => TextOf(Encoding.Unicode.GetBytes(text)).Should().BeNull();

    /// <summary>Compilers put wide characters at even addresses. One byte off, "lName" is a row of Chinese signs.</summary>
    [Fact]
    public void Wide_characters_begin_at_an_even_address()
    {
        TextOf([.. Encoding.Unicode.GetBytes("lName"), 0, 0], at: 1).Should().BeNull();
        TextOf([0, .. "valve"u8], at: 1).Should().Be("valve");
    }

    [Fact]
    public void The_end_of_a_text_is_the_place_of_its_zero()
    {
        var image = Read(new TestPe.Extras { Data = [.. "valve"u8, 0, 0, 0, .. Encoding.Unicode.GetBytes("valve"), 0, 0] });

        image.TextAt(TestPe.DataAddress, out var end).Should().Be("valve");
        end.Should().Be(TestPe.DataAddress + 5);
        image.TextAt(TestPe.DataAddress + 8, out end).Should().Be("valve");
        end.Should().Be(TestPe.DataAddress + 18);
    }

    [Fact]
    public void A_table_of_addresses_is_no_text()
    {
        // As UTF-16, each address would be a Chinese character and a letter.
        byte[] table = [.. BitConverter.GetBytes(0x00405b30), .. BitConverter.GetBytes(0x00406b30), .. BitConverter.GetBytes(0x00407b30)];

        TextOf(table).Should().BeNull();
    }

    [Theory]
    [InlineData(0UL)]
    [InlineData(0x3FFFFFUL)]
    [InlineData(0x40F000UL)] // Inside the range, and in no section
    [InlineData(0x410000UL)]
    [InlineData(ulong.MaxValue)]
    public void An_address_outside_the_sections_has_no_text(ulong address) =>
        Read(new TestPe.Extras { Data = "valve\0"u8.ToArray() }).TextAt(address).Should().BeNull();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Build_data_of_a_native_program_is_read(bool oldPdb)
    {
        var build = Read(new TestPe.Extras
        {
            Pdb = @"C:\Users\jane.doe\source\ValvePanel\Debug\ValvePanel.pdb", OldPdb = oldPdb,
            Version = [("CompanyName", "Valve Ltd."), ("FileDescription", "Shows the valves.\r\nAll of them."), ("FileVersion", "1.2.0.7"), ("ProductName", "Valve Tools"), ("LegalCopyright", "Copyright © Valve 2009"), ("Comments", "Not asked for")],
        }).Build;

        build.Should().BeEquivalentTo(new ProgramBuild
        {
            PdbPath = @"C:\Users\(user)\source\ValvePanel\Debug\ValvePanel.pdb", Processor = "x86", FileVersion = "1.2.0.7",
            Product = "Valve Tools", Company = "Valve Ltd.", Copyright = "Copyright © Valve 2009", Description = "Shows the valves. All of them.",
        });
    }

    [Fact]
    public void What_the_program_does_not_say_is_missing_and_what_is_too_long_is_a_problem()
    {
        Read(new TestPe.Extras()).Build.Should().BeEquivalentTo(new ProgramBuild { Processor = "x86" });
        Read(new TestPe.Extras { Machine = 0x1F0 }).Build.Processor.Should().BeNull();
        var build = Read(new TestPe.Extras { Pdb = @"D:\" + new string('p', 1500) + ".pdb", Version = [("ProductName", new string('x', 1500)), ("CompanyName", " ")] }).Build;
        build.Should().BeEquivalentTo(new ProgramBuild { Processor = "x86", Problems = ["the path of the PDB file, because it is too long", "the product, because it is too long"] });
    }

    [Theory]
    [InlineData(3, false, true)]
    [InlineData(2, false, false)]
    [InlineData(3, true, null)] // Only a program is started.
    [InlineData(1, false, null)] // A driver.
    [InlineData(0, false, null)]
    public void The_header_says_whether_it_is_a_console_program(int subsystem, bool isLibrary, bool? expected)
    {
        foreach (var is64Bit in (bool[])[false, true])
            Read(new TestPe.Extras { Subsystem = (ushort)subsystem, IsLibrary = isLibrary }, is64Bit).Build.IsConsole.Should().Be(expected);
    }

    [Fact]
    public void A_damaged_version_resource_is_a_problem()
    {
        var image = TestPe.Create([], extras: new TestPe.Extras { Version = [("ProductName", "Valve Tools")] });
        var key = image.AsSpan().IndexOf(Encoding.Unicode.GetBytes("VS_VERSION_INFO"));
        // The place of the version data, which stands before it.
        BitConverter.GetBytes(0x7000_0000).CopyTo(image, key - 6 - 16);

        PeImage.Read(image)!.Build.Problems.Should().Equal("the version data, because it is damaged");
    }

    [Fact]
    public void Damaged_image_gives_no_text_and_no_error()
    {
        foreach (var damaged in (byte[][])[[], "no program"u8.ToArray(), "MZ"u8.ToArray()])
            PeImage.Read(damaged).Should().BeNull();

        var image = TestPe.Create(["KERNEL32.dll"], extras: new TestPe.Extras { Data = "valve\0"u8.ToArray(), Pdb = @"D:\ValvePanel.pdb", Version = [("ProductName", "Valve Tools")] });
        for (var length = 0; length < image.Length; length += 3)
            Use(image[..length]);
        // Every byte of the headers and tables once.
        for (var at = 0; at < image.Length; at++)
        {
            var changed = (byte[])image.Clone();
            changed[at] = 0xFF;
            Use(changed);
        }

        static void Use(byte[] bytes)
        {
            if (PeImage.Read(bytes) is not { } image)
                return;
            image.Build.Should().NotBeNull();
            foreach (var address in (ulong[])[image.First, TestPe.DataAddress, image.Last - 1, image.Last])
                image.TextAt(address);
        }
    }

    // ── Short texts ──────────────────────────────────────────────────────────

    private static IReadOnlyList<string> ShortTexts(byte[] data, int at = 0, bool isReadOnly = true) =>
        Read(new TestPe.Extras { Data = data, IsDataReadOnly = isReadOnly }).ShortTextsAt(TestPe.DataAddress + (ulong)at, out _);

    [Theory]
    [InlineData("Y")]
    [InlineData("/r")]
    [InlineData("yes")]
    public void A_short_text_is_read_in_both_forms(string text)
    {
        ShortTexts([.. Encoding.ASCII.GetBytes(text), 0, 0, 0, 0]).Should().Equal(text);
        ShortTexts([.. Encoding.Unicode.GetBytes(text), 0, 0, 0, 0]).Should().Contain(text).And.HaveCount($"{text}".Length == 1 ? 1 : 2, "the first letter with its zero is a text too");
    }

    [Fact]
    public void Letters_of_another_language_are_read_with_two_bytes_only()
    {
        ShortTexts([.. Encoding.Unicode.GetBytes("für"), 0, 0]).Should().Equal("f", "für");
        ShortTexts([.. Encoding.Latin1.GetBytes("für"), 0]).Should().BeEmpty();
        ShortTexts([.. Encoding.Unicode.GetBytes("好"), 0, 0]).Should().Equal(["}Y"], "two letters of one byte look the same");
    }

    [Fact]
    public void Only_data_that_nothing_changes_has_short_texts()
    {
        ShortTexts([.. "Y"u8, 0, 0, 0], isReadOnly: false).Should().BeEmpty();
        ShortTexts([.. "valve"u8, 0, 0, 0]).Should().BeEmpty("it is a long one");
        ShortTexts([0, 0, 0, 0]).Should().BeEmpty();
        ShortTexts([7, 0, 0, 0]).Should().BeEmpty();
        ShortTexts([.. "yes"u8]).Should().BeEmpty("it has no end");
        var image = Read(new TestPe.Extras { Data = [.. "Y"u8, 0], IsDataReadOnly = true });
        image.ShortTextsAt(0x401000, out _).Should().BeEmpty("there is code");
        image.ShortTextsAt(ulong.MaxValue, out _).Should().BeEmpty();
    }
}
