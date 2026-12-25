using Xunit;

namespace GenshinValhalla.Tests;

public class VirtualKeyLabelTests
{
    [Theory]
    [InlineData(0,"未绑定")]
    [InlineData(18,"Alt")]
    [InlineData(45,"Insert")]
    [InlineData(46,"Delete")]
    [InlineData(48,"0")]
    [InlineData(65,"A")]
    [InlineData(97,"小键盘 1")]
    [InlineData(107,"小键盘 +")]
    [InlineData(123,"F12")]
    [InlineData(164,"LAlt")]
    [InlineData(173,"Mute")]
    [InlineData(179,"Play/Pause")]
    [InlineData(186,";")]
    [InlineData(187,"=")]
    [InlineData(188,",")]
    [InlineData(189,"-")]
    [InlineData(190,".")]
    [InlineData(191,"/")]
    [InlineData(192,"`")]
    [InlineData(219,"[")]
    [InlineData(220,"\\")]
    [InlineData(221,"]")]
    [InlineData(222,"'")]
    [InlineData(7,"Custom（7）")]
    [InlineData(500,"Custom（500）")]
    public void ShowsKeycapOrPreservesUnknownCode(int code,string label) =>
        Assert.Equal(label,VirtualKeyLabel.FromCode(code));

    [Fact]
    public void NoVirtualKeyFallsBackToABareNumber()
    {
        for (int code=1;code<=254;code++)
        {
            var label=VirtualKeyLabel.FromCode(code);
            Assert.False(string.IsNullOrWhiteSpace(label));
            Assert.NotEqual(code.ToString(),label);
        }
    }
}
