using System;
using libfintx.FinTS;
using Xunit;

namespace libfintx.Tests;

public class Test_ChipTanFlickerCode
{
    // HHD 1.4: LC 029, start code 8701 1234567, DE1 1234567890, DE2 1,00
    private const string HhdUc = "029" + "87" + "01" + "1234567" + "10" + "1234567890" + "04" + "1,00";

    // Expected renderings from hbci4java's FlickerTest, the implementation this class was ported from. The LC
    // in front counts bytes, not hex characters.
    [Theory]
    [InlineData("0248A0120452019980812345678", "0D85012045201998041234567855")]
    [InlineData("039870110490631098765432100812345678041,00", "1784011049063F059876543210041234567844312C303019")]
    public void Render_Matches_HBCI4Java(string challenge, string expected)
    {
        Assert.Equal(expected, new FlickerCode(challenge).Render());
    }

    [Fact]
    public void Reads_Code_From_Binary_HHD_UC_Element()
    {
        var hitan = $"HITAN:5:6:4+4++4711-0815+Bitte scannen Sie die Grafik.+@{HhdUc.Length}@{HhdUc}+20261003:135345";

        var code = Helper.ExtractChipTanFlickerCode(hitan);

        Assert.Equal(HhdUc, code);
        Assert.False(string.IsNullOrEmpty(new FlickerCode(code).Render()));
    }

    [Fact]
    public void Reads_Code_From_Challenge_Text()
    {
        var hitan = $"HITAN:5:6:4+4++4711-0815+CHLGUC 0028{HhdUc.Substring(1)}CHLGTEXT0030 Bitte scannen Sie die Grafik.";

        var code = Helper.ExtractChipTanFlickerCode(hitan);

        Assert.Equal(new FlickerCode(HhdUc), new FlickerCode(code));
    }

    [Theory]
    [InlineData("HITAN:5:6:4+4++4711-0815+Bitte geben Sie die TAN ein.")]
    [InlineData("HITAN:5:6:4+4++4711-0815+CHLGUC0000CHLGTEXT Bitte geben Sie die TAN ein.")]
    [InlineData("HITAN:5:6:4+4++4711-0815+Bitte geben Sie die TAN ein.+@0@")]
    [InlineData("")]
    [InlineData(null)]
    public void Returns_Null_Without_Flicker_Code(string hitan)
    {
        Assert.Null(Helper.ExtractChipTanFlickerCode(hitan));
    }

    [Fact]
    public void Renders_Code_From_HITAN()
    {
        var hitan = $"HITAN:5:6:4+4++4711-0815+Bitte scannen Sie die Grafik.+@{HhdUc.Length}@{HhdUc}";

        Assert.Equal(new FlickerCode(HhdUc).Render(), Helper.RenderChipTanFlickerCode(hitan, null));
    }

    [Theory]
    [InlineData("HITAN:5:6:4+4++4711-0815+Bitte geben Sie die TAN ein.")]
    [InlineData("HITAN:5:6:4+4++4711-0815+Bitte scannen Sie die Grafik.+@6@0298ZZ")]
    [InlineData("HITAN:5:6:4+4++4711-0815+CHLGUC0012ABCDEFGHCHLGTEXT Bitte scannen Sie die Grafik.")]
    public void Malformed_Or_Missing_Code_Renders_Nothing(string hitan)
    {
        Assert.Null(Helper.RenderChipTanFlickerCode(hitan, null));
    }

    [Fact]
    public void Empty_CHLGUC_Section_Is_A_Format_Error()
    {
        Assert.Throws<FormatException>(() => new FlickerCode("CHLGUCCHLGTEXT"));
    }
}
