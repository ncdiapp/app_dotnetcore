using App.BL;
using Xunit;

namespace APP.BL.Tests.TenantBusiness
{
    public class ServerUrlSettingsTests
    {
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("http://server:5000")]
        [InlineData("https://crm.acme.com")]
        [InlineData("http://localhost:5000/")]
        public void Good_or_empty_addresses_are_accepted(string url)
            => Assert.Null(ServerUrlSettingsBL.ValidateBaseUrl(url, "x"));

        [Theory]
        [InlineData("server:5000")]
        [InlineData("ftp://server")]
        [InlineData("http://server/appai")]
        [InlineData("http://server:5000/?a=1")]
        [InlineData("not a url")]
        public void Bad_addresses_are_rejected(string url)
            => Assert.NotNull(ServerUrlSettingsBL.ValidateBaseUrl(url, "--public-url"));

        [Fact]
        public void Plan_builds_both_settings_from_the_base_addresses()
        {
            var plan = ServerUrlSettingsBL.Plan("http://srv01:5000/", "http://localhost:5000");
            Assert.Equal(2, plan.Count);
            Assert.Equal("ApplicationURL", plan[0].SetupCode);
            Assert.Equal("http://srv01:5000/appai", plan[0].NewValue);
            Assert.Equal(ServerUrlSettingsBL.SeededApplicationUrl, plan[0].SeededValue);
            Assert.Equal("InternalApiRestEndPoint", plan[1].SetupCode);
            Assert.Equal("http://localhost:5000/appai/webapi/PluginApi", plan[1].NewValue);
            Assert.Equal(ServerUrlSettingsBL.SeededInternalApiUrl, plan[1].SeededValue);
        }

        [Fact]
        public void Plan_is_empty_when_no_address_is_given_so_upgrades_change_nothing()
            => Assert.Empty(ServerUrlSettingsBL.Plan(null, " "));
    }
}
