using System.Text;
using IronHive.Cli.Infrastructure;

namespace IronHive.Host.Tests.Infrastructure;

public class StandardStreamsTests
{
    [Fact]
    public void ARedirectedWriter_WritesUtf8WithoutAMark_AsItGoes()
    {
        using var bytes = new MemoryStream();
        var writer = StandardStreams.Writer(bytes);

        writer.Write("사과");

        Assert.Equal(Encoding.UTF8.GetBytes("사과"), bytes.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARedirectedReader_ReadsUtf8_WithOrWithoutAMark(bool mark)
    {
        byte[] bytes = [.. mark ? Encoding.UTF8.GetPreamble() : [], .. Encoding.UTF8.GetBytes("사과\n")];

        Assert.Equal("사과", StandardStreams.Reader(new MemoryStream(bytes)).ReadLine());
    }
}
