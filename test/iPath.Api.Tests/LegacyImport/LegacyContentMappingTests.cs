using iPath.Application.LegacyImport;
using iPath.Domain.Cases;
using iPath.Infrastructure.LegacyImport;

namespace iPath.Api.Tests.LegacyImport;

// The real shapes (P1c, P1d census): descriptions are plain text with line breaks or HTML from a rich-text editor,
// decided per case; the old "type" is free text; the per-case options are elements holding 0 or 1. Synthetic values.
public sealed class LegacyContentMappingTests
{
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("<description><![CDATA[Größe < 5 mm & mehr\r\nZeile zwei\nZeile drei]]></description>", "Größe < 5 mm & mehr\nZeile zwei\nZeile drei")]
    [InlineData("<description><![CDATA[a <b and c, x<y, 3 <5 mm, <<Pfeil]]></description>", "a <b and c, x<y, 3 <5 mm, <<Pfeil")]
    [InlineData("<description><![CDATA[Wert &amp; mehr <unbekannt> https://slides.example.org/view?id=1]]></description>", "Wert &amp; mehr <unbekannt> https://slides.example.org/view?id=1")]
    public void CaseValuesOf_PlainDescription_StoredAsPlainText(string elements, string expected)
    {
        var (values, _) = Map(elements);

        (values.Description, values.DescriptionFormat).Should().Be((expected, DescriptionFormat.Plain));
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("<description html=\"1\"><![CDATA[nur Text]]></description>", "nur Text")]
    [InlineData("<description><![CDATA[<p>Befund <strong>fett</strong>&nbsp;</p>]]></description>", "<p>Befund <strong>fett</strong>&nbsp;</p>")]
    [InlineData("<description><![CDATA[Zeile<br>zwei]]></description>", "Zeile<br>zwei")]
    [InlineData("<description><![CDATA[Zeile<BR/>zwei]]></description>", "Zeile<BR/>zwei")]
    [InlineData("<description>&lt;P class=\"x\"&gt;escaped&lt;/P&gt;</description>", "<P class=\"x\">escaped</P>")]
    [InlineData("<description><![CDATA[see <a href=\"https://slides.example.org/1\">slide</a>]]></description>", "see <a href=\"https://slides.example.org/1\">slide</a>")]
    public void CaseValuesOf_HtmlDescription_StoredAsLegacyHtml(string elements, string expected)
    {
        var (values, _) = Map(elements);

        (values.Description, values.DescriptionFormat).Should().Be((expected, DescriptionFormat.LegacyHtml));
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("<type>12-26</type>", "12-26")]
    [InlineData("<type>Konsil</type>", "Konsil")]
    [InlineData("<type>  2024/7 </type>", "2024/7")]
    [InlineData("<type></type>", null)]
    [InlineData("", null)]
    public void CaseValuesOf_LegacyType_KeptAsLegacyTypeNeverCaseType(string elements, string? expected)
    {
        var (values, legacy) = Map(elements);

        (values.CaseType, legacy.LegacyType).Should().Be(((string?)null, expected));
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("<option_hidecomments>1</option_hidecomments><option_allowadd>1</option_allowadd>", true, true)]
    [InlineData("<option_hidecomments>0</option_hidecomments><option_allowadd>0</option_allowadd>", false, false)]
    [InlineData("<option_hidecomments> 1 </option_hidecomments><option_allowadd>yes</option_allowadd>", true, true)]
    [InlineData("<option_hidecomments>2</option_hidecomments><option_allowadd></option_allowadd>", true, false)]
    [InlineData("<option_hidecomments></option_hidecomments><option_allowadd>0</option_allowadd>", false, false)]
    [InlineData("<description>option_hidecomments 1</description>", false, false)]
    public void CaseValuesOf_Options_ParsedFromTheirElements(string elements, bool hidden, bool allowAdd)
    {
        var (_, legacy) = Map(elements);

        (legacy.CommentsHiddenUntilOwnComment, legacy.LegacyAllowAdd).Should().Be((hidden, allowAdd));
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("<filename>7.pdf</filename><origname>Befund.pdf</origname><mimetype>application/pdf</mimetype>", "Befund.pdf", "application/pdf")]
    [InlineData("<filename>7.doc</filename>", "7.doc", "application/msword")]
    [InlineData("<filename>7.pdf</filename><origname>C:/scans/Bericht.pdf</origname><mimetype></mimetype>", "Bericht.pdf", "application/pdf")]
    [InlineData("<filename>7.bin</filename><mimetype>text/html</mimetype>", "7.bin", "text/html")]
    [InlineData("<filename>7.pptx</filename><mimetype>application/vnd.openxmlformats-officedocument.presentationml.presentation</mimetype>", "7.pptx", "application/octet-stream")]
    [InlineData("<filename>7.xyz</filename><mimetype>not a type</mimetype>", "7.xyz", "application/octet-stream")]
    [InlineData("<mimetype>Text/Plain</mimetype>", "file-7", "text/plain")]
    [InlineData("<origname>../../secret/x.pdf</origname>", "x.pdf", "application/pdf")]
    public void FileOf_NamesAndTypes_PreferOriginalNameAndDeclaredType(string elements, string name, string type)
    {
        var fields = FileFields(elements);

        (fields.OriginalFileName, fields.ContentType).Should().Be((name, type));
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("<description>  Zwei Zeilen  </description>", "Zwei Zeilen")]
    [InlineData("<description> </description>", null)]
    [InlineData("", null)]
    public void FileOf_Description_TrimmedOrAbsent(string elements, string? expected) =>
        FileFields(elements).Description.Should().Be(expected);

    [Fact(Timeout = TestTimeouts.Flow)]
    public void FileOf_OverlongDescription_CutAndReportedAsTruncated()
    {
        var problems = new List<LegacyProblem>();
        var xml = $"<data><description>{new string('a', CaseDocument.DescriptionMaxLength + 5)}</description></data>";
        var fields = LegacyContentMapping.FileOf(7, LegacyContentMapping.Fields(7, new LegacyText(xml, xml, null), problems), problems);

        fields.Description!.Length.Should().Be(CaseDocument.DescriptionMaxLength);
        problems.Should().ContainSingle(p => p.Field == "description" && p.Kind == LegacyProblemKinds.Truncated);
    }

    private static LegacyFileFields FileFields(string elements)
    {
        var xml = $"<data>{elements}</data>";
        var problems = new List<LegacyProblem>();
        return LegacyContentMapping.FileOf(7, LegacyContentMapping.Fields(7, new LegacyText(xml, xml, null), problems), problems);
    }

    // SUB1: the legacy subtitle is its own field and never part of the description, in either format.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("<subtitle>Typ A</subtitle><description><![CDATA[<p>x</p>]]></description>", "Typ A", "<p>x</p>", DescriptionFormat.LegacyHtml)]
    [InlineData("<subtitle>Typ &quot;A&quot; &amp; B</subtitle><description>Text</description>", "Typ \"A\" & B", "Text", DescriptionFormat.Plain)]
    [InlineData("<subtitle>Nur Untertitel</subtitle>", "Nur Untertitel", null, DescriptionFormat.Plain)]
    [InlineData("<subtitle>  </subtitle><description>Text</description>", null, "Text", DescriptionFormat.Plain)]
    [InlineData("<subtitle></subtitle>", null, null, DescriptionFormat.Plain)]
    [InlineData("<description>Text</description>", null, "Text", DescriptionFormat.Plain)]
    public void CaseValuesOf_Subtitle_IsItsOwnFieldAndNotInTheDescription(string elements, string? subtitle, string? description, DescriptionFormat format)
    {
        var (values, _) = Map(elements);

        (values.Subtitle, values.Description, values.DescriptionFormat).Should().Be((subtitle, description, format));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void CaseValuesOf_SubtitleWithLineBreaks_OneLineAndReported()
    {
        var problems = new List<LegacyProblem>();
        var fields = new Dictionary<string, string> { ["title"] = "T", ["subtitle"] = "Zeile eins\r\n  Zeile zwei\nZeile drei" };

        var (values, _) = LegacyContentMapping.CaseValuesOf(1, fields, problems);

        values.Subtitle.Should().Be("Zeile eins Zeile zwei Zeile drei");
        problems.Should().ContainSingle().Which.Should().Be(new LegacyProblem(1, "subtitle", LegacyProblemKinds.LineBreaksCollapsed));
        Case.Validate(values).IsSuccess.Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void CaseValuesOf_SubtitleTooLong_CutAtTheLimitAndReported()
    {
        var problems = new List<LegacyProblem>();
        var fields = new Dictionary<string, string> { ["title"] = "T", ["subtitle"] = new string('s', Case.SubtitleMaxLength + 25) };

        var (values, _) = LegacyContentMapping.CaseValuesOf(1, fields, problems);

        values.Subtitle.Should().HaveLength(Case.SubtitleMaxLength);
        problems.Should().ContainSingle().Which.Should().Be(new LegacyProblem(1, "subtitle", LegacyProblemKinds.Truncated));
        Case.Validate(values).IsSuccess.Should().BeTrue();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(0x0A)]
    [InlineData(0x0D)]
    [InlineData(0x85)]
    [InlineData(0x0B)]
    [InlineData(0x0C)]
    [InlineData(0x2028)]
    [InlineData(0x2029)]
    public void CaseValuesOf_SubtitleWithAnyKindOfLineBreak_OneLineAndReported(int code)
    {
        var problems = new List<LegacyProblem>();
        var fields = new Dictionary<string, string> { ["title"] = "T", ["subtitle"] = $"eins{(char)code}zwei" };

        var (values, _) = LegacyContentMapping.CaseValuesOf(1, fields, problems);

        values.Subtitle.Should().Be("eins zwei");
        problems.Should().ContainSingle().Which.Kind.Should().Be(LegacyProblemKinds.LineBreaksCollapsed);
        Case.Validate(values).IsSuccess.Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void CaseValuesOf_SubtitleCutInsideASurrogatePair_DropsTheWholePair()
    {
        var problems = new List<LegacyProblem>();
        var fields = new Dictionary<string, string> { ["title"] = "T", ["subtitle"] = new string('s', Case.SubtitleMaxLength - 1) + char.ConvertFromUtf32(0x1F600) + "tail" };

        var (values, _) = LegacyContentMapping.CaseValuesOf(1, fields, problems);

        values.Subtitle.Should().Be(new string('s', Case.SubtitleMaxLength - 1));
        problems.Should().ContainSingle().Which.Kind.Should().Be(LegacyProblemKinds.Truncated);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void CaseValuesOf_SubtitleWithMarkup_StoredLiterallyAsText()
    {
        var (values, _) = Map("<subtitle><![CDATA[<script>alert(1)</script> & <b>x</b>]]></subtitle>");

        values.Subtitle.Should().Be("<script>alert(1)</script> & <b>x</b>");
    }

    private static (CaseValues Values, LegacyCaseFields Legacy) Map(string elements)
    {
        var xml = $"<data><title>T</title>{elements}</data>";
        var problems = new List<LegacyProblem>();
        return LegacyContentMapping.CaseValuesOf(1, LegacyContentMapping.Fields(1, new LegacyText(xml, xml, null), problems), problems);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(0x0A)]
    [InlineData(0x0D)]
    [InlineData(0x85)]
    [InlineData(0x0B)]
    [InlineData(0x0C)]
    [InlineData(0x2028)]
    [InlineData(0x2029)]
    public void CaptionAndImageComment_AnyLineBreak_CaptionIsADescriptionAndEqualsTheSameTextWithNewlines(int lineBreak)
    {
        var fields = new Dictionary<string, string>
        {
            ["description"] = "one" + (char)lineBreak + "two",
            ["comment"] = "one\ntwo",
        };
        var problems = new List<LegacyProblem>();

        var caption = LegacyContentMapping.CaptionOf(7, fields, problems);
        var comment = LegacyContentMapping.ImageCommentOf(7, fields, problems);

        caption.Should().Be(((string?)null, (string?)"one\ntwo"));
        comment.Should().Be(("one\ntwo", true));
    }
}
