using ExchangeBL;
using Xunit;

namespace APP.BL.Tests.Integration
{
    public class ApiRequestUrlCombineTests
    {
        [Fact]
        public void BaseUrl_with_app_path_and_no_trailing_slash_keeps_path_prefix()
        {
            // Regression: HttpClient used to turn this into http://localhost/webapi/...
            var uri = Helper.ResolveApiRequestUri(
                "http://localhost/PlmAg",
                "webapi/DataExchange/Material_GetAllR?dataparam=[]");

            Assert.Equal(
                "http://localhost/PlmAg/webapi/DataExchange/Material_GetAllR?dataparam=[]",
                uri.AbsoluteUri);
        }

        [Fact]
        public void Leading_slash_on_relative_url_still_appends_under_base_path()
        {
            var uri = Helper.ResolveApiRequestUri(
                "http://localhost/PlmAg/",
                "/webapi/DataExchange/Material_GetAllR");

            Assert.Equal(
                "http://localhost/PlmAg/webapi/DataExchange/Material_GetAllR",
                uri.AbsoluteUri);
        }

        [Fact]
        public void Host_only_base_with_path_in_url_works()
        {
            var uri = Helper.ResolveApiRequestUri(
                "http://localhost",
                "PlmAg/webapi/DataExchange/Material_GetAllR");

            Assert.Equal(
                "http://localhost/PlmAg/webapi/DataExchange/Material_GetAllR",
                uri.AbsoluteUri);
        }

        [Fact]
        public void Absolute_url_is_unchanged_and_http_scheme_slashes_preserved()
        {
            var uri = Helper.ResolveApiRequestUri(
                "http://localhost/PlmAg",
                "https://api.example.com/v1//items");

            Assert.Equal("https://api.example.com/v1/items", uri.AbsoluteUri);
        }

        [Fact]
        public void EnsureTrailingSlash_appends_when_missing()
        {
            Assert.Equal("http://localhost/PlmAg/", Helper.EnsureTrailingSlash("http://localhost/PlmAg"));
            Assert.Equal("http://localhost/PlmAg/", Helper.EnsureTrailingSlash("http://localhost/PlmAg/"));
        }
    }
}
