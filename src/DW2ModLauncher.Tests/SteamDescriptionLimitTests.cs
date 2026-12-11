using DW2ModLauncher.Core.Services.Publishing;
using Xunit;

namespace DW2ModLauncher.Tests
{
    public class SteamDescriptionLimitTests
    {
        [Fact]
        public void TextAtTheLimitFits()
        {
            Assert.Equal(0, SteamDescriptionLimit.Over(new string('a', SteamDescriptionLimit.MaxBytes)));
        }

        [Fact]
        public void OneByteOverIsOverByOne()
        {
            Assert.Equal(1, SteamDescriptionLimit.Over(new string('a', SteamDescriptionLimit.MaxBytes + 1)));
        }

        [Fact]
        public void SizeCountsUtf8BytesNotCharacters()
        {
            Assert.Equal(6, SteamDescriptionLimit.Size("日本"));
            Assert.Equal(0, SteamDescriptionLimit.Size(null));
        }
    }
}
