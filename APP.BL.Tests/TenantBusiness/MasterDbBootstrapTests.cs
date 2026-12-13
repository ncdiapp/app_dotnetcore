using System;
using App.BL;
using Xunit;

namespace APP.BL.Tests.TenantBusiness
{
    public class MasterDbBootstrapTests
    {
        [Theory]
        [InlineData(null, AppDatabaseMode.SplitDatabase)]
        [InlineData("", AppDatabaseMode.SplitDatabase)]
        [InlineData("SplitDatabase", AppDatabaseMode.SplitDatabase)]
        [InlineData("SingleDatabase", AppDatabaseMode.SingleDatabase)]
        [InlineData(" singledatabase ", AppDatabaseMode.SingleDatabase)]
        public void ParseMode_ReadsKnownValues_AndDefaultsToSplit(string value, AppDatabaseMode expected)
            => Assert.Equal(expected, MasterDbBootstrapBL.ParseMode(value));

        [Theory]
        [InlineData("SingelDatabase")]
        [InlineData("7")]
        public void ParseMode_RejectsUnknownValues_InsteadOfSilentlyUsingSplit(string value)
            => Assert.Throws<InvalidOperationException>(() => MasterDbBootstrapBL.ParseMode(value));

        [Theory]
        [InlineData("M001__MasterOnlyTables", true)]
        [InlineData("M002__MasterSharedTables", false)]
        [InlineData("M003__MasterReferenceData", true)]
        [InlineData("V001__InitialTenantSchema", false)]
        public void SingleDatabase_SkipsSharedTablesScript_AndTenantScripts(string version, bool expected)
            => Assert.Equal(expected, MasterDbBootstrapBL.IsMasterScriptIncluded(AppDatabaseMode.SingleDatabase, version));

        [Theory]
        [InlineData("M001__MasterOnlyTables", true)]
        [InlineData("M002__MasterSharedTables", true)]
        [InlineData("M003__MasterReferenceData", true)]
        [InlineData("V001__InitialTenantSchema", false)]
        public void SplitDatabase_AppliesAllMasterScripts(string version, bool expected)
            => Assert.Equal(expected, MasterDbBootstrapBL.IsMasterScriptIncluded(AppDatabaseMode.SplitDatabase, version));

        [Fact]
        public void HasCompanyDetails_IsFalseForEmptyRequest_AndTrueWhenAnythingIsSupplied()
        {
            Assert.False(MasterDbBootstrapBL.HasCompanyDetails(null));
            Assert.False(MasterDbBootstrapBL.HasCompanyDetails(new MasterBootstrapRequest()));
            Assert.True(MasterDbBootstrapBL.HasCompanyDetails(new MasterBootstrapRequest { CompanyName = "Acme" }));
            // A partly filled request is not "schema only": it must fail validation, not silently skip the company.
            Assert.NotNull(MasterDbBootstrapBL.ValidateRequest(new MasterBootstrapRequest { CompanyName = "Acme" }));
        }

        [Fact]
        public void ValidateRequest_AcceptsCompleteRequest()
            => Assert.Null(MasterDbBootstrapBL.ValidateRequest(Valid()));

        [Fact]
        public void ValidateRequest_RejectsMissingFields()
        {
            var r = Valid();
            r.AdminPassword = " ";
            Assert.NotNull(MasterDbBootstrapBL.ValidateRequest(r));
            Assert.NotNull(MasterDbBootstrapBL.ValidateRequest(null));
        }

        [Theory]
        [InlineData("Acme")]
        [InlineData("a")]
        [InlineData("has space")]
        public void ValidateRequest_RejectsBadDomain(string domain)
        {
            var r = Valid();
            r.DomainToken = domain;
            Assert.NotNull(MasterDbBootstrapBL.ValidateRequest(r));
        }

        private static MasterBootstrapRequest Valid() => new MasterBootstrapRequest
        {
            CompanyName = "Acme", DomainToken = "acme", AdminEmail = "admin@acme.test",
            AdminLoginName = "admin", AdminPassword = "not-a-real-password",
        };
    }
}
