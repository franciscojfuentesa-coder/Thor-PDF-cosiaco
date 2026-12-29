using System.Globalization;
using ThorPdf.Core.Reading;
using Xunit;

namespace ThorPdf.Core.Tests;

public class ZoomInputTests
{
    [Theory]
    [InlineData("137", 1.37)]
    [InlineData("137%", 1.37)]
    [InlineData(" 137 % ", 1.37)]
    [InlineData("137\u00a0%", 1.37)]
    [InlineData("137,5", 1.375)]
    [InlineData("137.5%", 1.375)]
    [InlineData("10", 0.1)]
    [InlineData("800", 8)]
    public void Percentages_AreUnderstood(string text, double zoom) => Assert.Equal(zoom, ZoomInput.Parse(text)!.Value, 9);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("%")]
    [InlineData("9")]
    [InlineData("9,9")]
    [InlineData("801")]
    [InlineData("800,1")]
    [InlineData("99999")]
    [InlineData("-100")]
    [InlineData("1e2")]
    [InlineData("100 100")]
    [InlineData("1.000,5")]
    [InlineData("cien")]
    [InlineData("∞")]
    public void AnythingElse_IsRefused(string? text) => Assert.Null(ZoomInput.Parse(text));

    [Fact]
    public void WhatIsShown_IsWhatWasWritten()
    {
        var es = CultureInfo.GetCultureInfo("es-CL");
        Assert.Equal("137 %", ZoomInput.Show(1.37, es));
        Assert.Equal("137,5 %", ZoomInput.Show(1.375, es));
        Assert.Equal("137.5 %", ZoomInput.Show(1.375, CultureInfo.InvariantCulture));
        Assert.Equal("123 %", ZoomInput.Show(1.23456, es)); // el de ajustar al ancho, redondeado
        for (int tenths = 100; tenths <= 8000; tenths++) Assert.Equal(tenths / 1000.0, ZoomInput.Parse(ZoomInput.Show(tenths / 1000.0, es))!.Value, 9);
    }
}
