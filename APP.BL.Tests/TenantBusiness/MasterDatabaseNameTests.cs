using App.BL;
using APP.LBL.DatabaseSpecific;
using Xunit;

namespace APP.BL.Tests.TenantBusiness
{
    public class MasterDatabaseNameTests
    {
        [Theory]
        [InlineData("AppMasterDB")]
        [InlineData("Acme_AppAI")]
        [InlineData("appai-prod.01")]
        public void Valid_names_are_accepted(string name)
            => Assert.Null(MasterDbBootstrapBL.ValidateDatabaseName(name));

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("a b")]
        [InlineData("x];DROP DATABASE y;--")]
        [InlineData("naïve")]
        [InlineData("master")]
        [InlineData("TempDB")]
        public void Unsafe_or_system_names_are_rejected(string name)
            => Assert.NotNull(MasterDbBootstrapBL.ValidateDatabaseName(name));

        [Fact]
        public void Name_over_100_characters_is_rejected()
            => Assert.NotNull(MasterDbBootstrapBL.ValidateDatabaseName(new string('a', 101)));

        [Fact]
        public void Catalog_defaults_to_AppMasterDB_and_empty_resets_to_default()
        {
            var original = AppCatalog.MasterName;
            try
            {
                AppCatalog.MasterName = "Acme";
                Assert.Equal("Acme", AppCatalog.MasterName);
                AppCatalog.MasterName = " ";
                Assert.Equal("AppMasterDB", AppCatalog.MasterName);
            }
            finally { AppCatalog.MasterName = original; }
        }
    }
}
