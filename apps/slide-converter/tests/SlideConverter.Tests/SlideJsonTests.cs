using System.IO.Compression;
using System.Text;

namespace SlideConverter.Tests;

/// <summary>CONV10-A: slide.json, the pixel size of the scanner file, is the one extra file a .dzi.zip may hold, in exactly one form.</summary>
public class SlideJsonTests
{
    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    private static CheckResult Check(Action<RawZip> change, string? descriptor = null)
    {
        var zip = RawZip.For(700, 500, 254, descriptor);
        change(zip);
        return OutputCheck.Verify(new MemoryStream(zip.ToBytes()));
    }

    private static CheckResult CheckWith(byte[] json, Func<RawZip.Item, RawZip.Item>? shape = null) =>
        Check(z => z.Items.Add(shape is null ? new RawZip.Item("slide.json", json) : shape(new RawZip.Item("slide.json", json))));

    // ------------------------------------------------------------------ writing

    [Theory]
    [InlineData(0.4999, 0.4999, 20.0, """{"mppX":0.4999,"mppY":0.4999,"magnification":20}""")]
    [InlineData(0.2272727, 0.2272727, 40.0, """{"mppX":0.227273,"mppY":0.227273,"magnification":40}""")]
    [InlineData(0.5, 0.25, null, """{"mppX":0.5,"mppY":0.25}""")]
    [InlineData(10.0, 0.01, 1.0, """{"mppX":10,"mppY":0.01,"magnification":1}""")]
    [InlineData(0.5, 0.5, 1.25, """{"mppX":0.5,"mppY":0.5,"magnification":1.25}""")]
    public void The_numbers_are_written_in_one_fixed_form(double x, double y, double? magnification, string expected)
    {
        var bytes = SlideJson.Render(x, y, magnification);
        bytes.Should().NotBeNull();
        Encoding.ASCII.GetString(bytes!).Should().Be(expected);
        SlideJson.IsValid(bytes!).Should().BeTrue();
    }

    [Theory]
    [InlineData(null, 0.5)]
    [InlineData(0.5, null)]
    [InlineData(0.009, 0.5)]
    [InlineData(0.5, 10.1)]
    [InlineData(0.0, 0.0)]
    [InlineData(-0.5, 0.5)]
    [InlineData(double.NaN, 0.5)]
    [InlineData(0.5, double.PositiveInfinity)]
    public void A_missing_or_implausible_pixel_size_gives_no_file(double? x, double? y) =>
        SlideJson.Render(x, y, 20).Should().BeNull();

    [Theory]
    [InlineData(0.5)]
    [InlineData(200.5)]
    [InlineData(500.0)]
    [InlineData(double.NaN)]
    public void An_implausible_magnification_is_left_out_and_the_pixel_size_stays(double magnification) =>
        Encoding.ASCII.GetString(SlideJson.Render(0.5, 0.5, magnification)!).Should().Be("""{"mppX":0.5,"mppY":0.5}""");

    // ------------------------------------------------------------------ the check

    [Fact]
    public void A_zip_with_a_valid_slide_json_passes_and_one_without_still_passes()
    {
        CheckWith(Ascii("""{"mppX":0.4999,"mppY":0.4999,"magnification":20}""")).Ok.Should().BeTrue();
        CheckWith(Ascii("""{"mppX":0.5,"mppY":0.25}""")).Ok.Should().BeTrue();
        Check(_ => { }).Ok.Should().BeTrue();
    }

    [Theory]
    [InlineData("""{"mppX":0.5,"mppY":0.5,"magnification":20}""" + "\n")]                  // a newline after it
    [InlineData("""{ "mppX":0.5,"mppY":0.5}""")]                                                // a space
    [InlineData("""{"mppX": 0.5,"mppY":0.5}""")]
    [InlineData("""{"mppY":0.5,"mppX":0.5}""")]                                                 // other order
    [InlineData("""{"mppX":0.5,"mppY":0.5,"magnification":20,"vendor":"x"}""")]               // an extra key
    [InlineData("""{"mppX":0.5,"mppY":0.5,"name":"Mueller"}""")]
    [InlineData("""{"mppX":0.5}""")]                                                            // mppX alone
    [InlineData("""{"mppY":0.5}""")]
    [InlineData("""{"magnification":20}""")]
    [InlineData("""{"mppX":0.5,"mppY":0.5,"magnification":0.5}""")]                           // out of range
    [InlineData("""{"mppX":0.5,"mppY":0.5,"magnification":201}""")]
    [InlineData("""{"mppX":0.009,"mppY":0.5}""")]
    [InlineData("""{"mppX":10.5,"mppY":0.5}""")]
    [InlineData("""{"mppX":0.50,"mppY":0.5}""")]                                               // not the canonical text of the number
    [InlineData("""{"mppX":00.5,"mppY":0.5}""")]
    [InlineData("""{"mppX":.5,"mppY":0.5}""")]
    [InlineData("""{"mppX":5e-1,"mppY":0.5}""")]
    [InlineData("""{"mppX":0.5000001,"mppY":0.5}""")]                                          // seven decimals
    [InlineData("""{"mppX":-0.5,"mppY":0.5}""")]
    [InlineData("""{"mppX":"0.5","mppY":0.5}""")]                                              // a string
    [InlineData("""{"mppX":null,"mppY":0.5}""")]
    [InlineData("""{"mppX":[0.5],"mppY":0.5}""")]                                              // nesting
    [InlineData("""{"mppX":{"v":0.5},"mppY":0.5}""")]
    [InlineData("""{"mppX":0.5,"mppX":0.5,"mppY":0.5}""")]                                     // twice
    [InlineData("""{"mppX":0.5,"mppY":0.5}/*x*/""")]                                           // a comment
    [InlineData("""/*x*/{"mppX":0.5,"mppY":0.5}""")]
    [InlineData("""{"mppX":0.5,"mppY":0.5,}""")]                                               // a trailing comma
    [InlineData("""[0.5,0.5]""")]
    [InlineData("""0.5""")]
    [InlineData("")]
    [InlineData("not json at all")]
    [InlineData("{\"\\u006dppX\":0.5,\"mppY\":0.5}")]                                       // an escape in a name
    public void Anything_but_the_exact_form_is_refused(string text)
    {
        var result = CheckWith(Ascii(text));
        result.Ok.Should().BeFalse(text);
        result.Problem.Should().Be(CheckProblem.EntryNotAllowed);
    }

    [Fact]
    public void A_slide_json_with_a_byte_order_mark_a_non_ASCII_byte_or_a_control_byte_is_refused()
    {
        var good = Ascii("""{"mppX":0.5,"mppY":0.5}""");
        CheckWith([0xEF, 0xBB, 0xBF, .. good]).Ok.Should().BeFalse();
        CheckWith([.. good[..^1], 0xC3, 0xA9, .. good[^1..]]).Ok.Should().BeFalse();
        CheckWith([.. good, 0x00]).Ok.Should().BeFalse();
        CheckWith(Encoding.Unicode.GetBytes("""{"mppX":0.5,"mppY":0.5}""")).Ok.Should().BeFalse("UTF-16 is not ASCII");
    }

    [Fact]
    public void A_slide_json_over_256_bytes_is_refused()
    {
        var padded = Ascii("""{"mppX":0.5,"mppY":0.5,"magnification":20""" + new string(' ', 300) + "}");
        CheckWith(padded).Ok.Should().BeFalse();
        SlideJson.IsValid(new byte[257]).Should().BeFalse();
    }

    [Fact]
    public void Another_extra_file_or_another_place_or_another_name_is_still_refused()
    {
        var good = Ascii("""{"mppX":0.5,"mppY":0.5}""");
        foreach (var name in new[] { "slide.JSON", "Slide.json", "slide.json.bak", "meta.json", "readme.txt", "slide_files/slide.json", "slide_files/0/slide.json", "x/slide.json", "/slide.json", "slide.json/", "slide.json ", "slide.json\u0000"})
        {
            Check(z => z.Items.Add(new RawZip.Item(name, good))).Ok.Should().BeFalse(name);
        }
        // Two of them.
        Check(z => { z.Items.Add(new RawZip.Item("slide.json", good)); z.Items.Add(new RawZip.Item("slide.json", good)); }).Ok.Should().BeFalse();
        // The right file next to another extra file.
        Check(z => { z.Items.Add(new RawZip.Item("slide.json", good)); z.Items.Add(new RawZip.Item("label.jpg", [1, 2, 3])); }).Ok.Should().BeFalse();
    }

    [Fact]
    public void A_slide_json_follows_the_zip_rules_of_every_other_entry()
    {
        var good = Ascii("""{"mppX":0.5,"mppY":0.5}""");
        CheckWith(good, i => i with { Method = 8 }).Ok.Should().BeFalse("entries are stored, not compressed");
        CheckWith(good, i => i with { Extra = [1, 2, 3, 4] }).Ok.Should().BeFalse("no extra field");
        CheckWith(good, i => i with { Comment = Ascii("secret") }).Ok.Should().BeFalse("no entry comment");
        CheckWith(good, i => i with { DosTime = 1234 }).Ok.Should().BeFalse("one fixed time");
    }

    [Fact]
    public void The_descriptor_and_the_tiles_are_still_checked_when_slide_json_is_there()
    {
        var good = Ascii("""{"mppX":0.5,"mppY":0.5}""");
        Check(z => { z.Items.Add(new RawZip.Item("slide.json", good)); z.Items.RemoveAll(i => i.Name == "slide_files/0/0_0.webp"); }).Ok.Should().BeFalse("a missing tile");
        Check(z => { z.Items.Add(new RawZip.Item("slide.json", good)); z.Items.RemoveAll(i => i.Name == "slide.dzi"); }).Ok.Should().BeFalse("no descriptor");
    }

    [Fact]
    public void The_packager_refuses_bytes_that_are_not_a_valid_slide_json()
    {
        using var f = new Fixture();
        var vipsBase = Path.Combine(f.Root, "t");
        File.WriteAllText(vipsBase + ".dzi", OutputCheck.DescriptorXml(1, 1, 254, TileFormat.Webp));
        var act = () => DziPackager.Pack(vipsBase, Path.Combine(f.Root, "bad.zip"), CancellationToken.None, null, Ascii("""{"mppX":0.5,"mppY":0.5,"name":"x"}"""));
        act.Should().Throw<InvalidDataException>("only the bytes SlideJson itself writes are ever packed");
    }

    [Fact]
    public async Task The_reader_takes_a_value_only_when_it_is_one_short_line()
    {
        // The fake prints one line for a field it knows; the rule is pinned on a value line that is too long.
        (await Convert("a.svs", "behavior=ok mppx=0.5 mppy=0.5 power=20")).Json.Should().NotBeNull();
        (await Convert("a.svs", "behavior=ok mppx=" + new string('0', 70) + ".5 mppy=0.5")).Json.Should().BeNull("a value line longer than 64 characters is not taken");
    }

    // ------------------------------------------------------------------ the conversion

    private static ConversionRequest Request(Fixture f, string source) => new(source, Path.Combine(f.Root, "out.dzi.zip"), Quality.Same, PictureFormat.Webp);

    private static async Task<(ConversionResult Result, string? Json)> Convert(string name, string spec)
    {
        using var f = new Fixture();
        var request = Request(f, f.Slide(name, spec));
        var result = await f.Pipeline().RunAsync(request, Fixture.NoProgress, CancellationToken.None);
        string? json = null;
        if (result.Outcome == Outcome.Done)
        {
            OutputCheck.Verify(request.OutputPath).Ok.Should().BeTrue();
            using var zip = ZipFile.OpenRead(request.OutputPath);
            if (zip.GetEntry("slide.json") is { } entry)
            {
                using var reader = new StreamReader(entry.Open());
                json = reader.ReadToEnd();
            }
        }
        return (result, json);
    }

    [Theory]
    [InlineData("a.svs")]
    [InlineData("a.ndpi")]
    [InlineData("a.mrxs")]
    public async Task A_scanner_file_with_a_pixel_size_gets_slide_json_with_the_numbers_and_nothing_else(string name)
    {
        var (result, json) = await Convert(name, "behavior=ok mppx=0.4999 mppy=0.5 power=40");
        result.Outcome.Should().Be(Outcome.Done, result.Detail);
        json.Should().Be("""{"mppX":0.4999,"mppY":0.5,"magnification":40}""");
    }

    [Fact]
    public async Task Without_a_pixel_size_or_with_an_implausible_one_there_is_no_file()
    {
        (await Convert("a.svs", "behavior=ok")).Json.Should().BeNull("the scanner file gives no pixel size");
        (await Convert("a.svs", "behavior=ok mppx=0.5")).Json.Should().BeNull("both x and y are needed");
        (await Convert("a.svs", "behavior=ok mppx=0.0001 mppy=0.0001 power=20")).Json.Should().BeNull("implausibly small");
        (await Convert("a.svs", "behavior=ok mppx=50 mppy=50 power=20")).Json.Should().BeNull("implausibly big");
        (await Convert("a.svs", "behavior=ok mppx=abc mppy=0.5")).Json.Should().BeNull("not a number");
        (await Convert("a.svs", "behavior=ok mppx=NaN mppy=0.5")).Json.Should().BeNull("not finite");
    }

    [Fact]
    public async Task An_implausible_magnification_is_left_out_and_the_pixel_size_is_kept()
    {
        (await Convert("a.svs", "behavior=ok mppx=0.25 mppy=0.25 power=500")).Json.Should().Be("""{"mppX":0.25,"mppY":0.25}""");
        (await Convert("a.svs", "behavior=ok mppx=0.25 mppy=0.25 power=x")).Json.Should().Be("""{"mppX":0.25,"mppY":0.25}""");
    }

    [Fact]
    public async Task A_VSI_gets_none_for_now()
    {
        var (result, json) = await Convert("v.vsi", "behavior=ok mppx=0.5 mppy=0.5 power=40");
        result.Outcome.Should().Be(Outcome.Done, result.Detail);
        json.Should().BeNull("nothing reads the scale of Bio-Formats yet");
    }

    [Fact]
    public async Task Only_numbers_reach_the_file_whatever_the_scanner_says()
    {
        // The fake's field values are text; only a number can become a number. Text that looks like a number with something around it does not.
        (await Convert("a.svs", "behavior=ok mppx=0.5;Mueller mppy=0.5")).Json.Should().BeNull();
        var (_, json) = await Convert("a.svs", "behavior=ok mppx=0.5 mppy=0.5 power=40");
        json.Should().NotContain("Mueller").And.MatchRegex("""^\{"mppX":[0-9.]+,"mppY":[0-9.]+,"magnification":[0-9.]+\}$""");
    }
}
