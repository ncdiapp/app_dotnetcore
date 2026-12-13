using System;
using System.Collections.Generic;
using System.IO;
using APP.Framework;
using Xunit;

namespace APP.BL.Tests.TenantBusiness
{
    public class StartupConfigValidatorTests
    {
        private static Func<string, string> From(Dictionary<string, string> values)
            => key => values.TryGetValue(key, out var v) ? v : null;

        [Fact]
        public void CompleteConfiguration_HasNoProblems()
        {
            var problems = StartupConfigValidator.FindProblems(From(new Dictionary<string, string>
            {
                ["ConnectionStrings:AppMasterDBConnectionString"] = "Server=.;Database=AppMasterDB;Integrated Security=true",
                ["AppConnectionStringEncryptionKey"] = "a-real-secret-value",
            }));
            Assert.Empty(problems);
        }

        [Fact]
        public void EmptyConfiguration_ReportsEveryMissingSetting_InOneList()
        {
            var problems = StartupConfigValidator.FindProblems(From(new Dictionary<string, string>()));
            Assert.Equal(2, problems.Count);
            Assert.Contains(problems, p => p.Contains("AppMasterDBConnectionString"));
            Assert.Contains(problems, p => p.Contains("AppConnectionStringEncryptionKey"));
        }

        [Fact]
        public void PlaceholderEncryptionKey_IsRejected()
        {
            var problems = StartupConfigValidator.FindProblems(From(new Dictionary<string, string>
            {
                ["ConnectionStrings:AppMasterDBConnectionString"] = "Server=.;Database=AppMasterDB",
                ["AppConnectionStringEncryptionKey"] = "CHANGE_THIS_TO_A_STRONG_RANDOM_SECRET_KEY_BEFORE_DEPLOY",
            }));
            Assert.Single(problems);
            Assert.Contains("placeholder", problems[0]);
        }
    }

    public class AppPathsTests
    {
        [Fact]
        public void DataRoot_DefaultsToApplicationFolder_WhenNothingIsConfigured()
        {
            var saved = Environment.GetEnvironmentVariable(AppPaths.DataRootEnvironmentVariable);
            try
            {
                Environment.SetEnvironmentVariable(AppPaths.DataRootEnvironmentVariable, null);
                Assert.Equal(AppDomain.CurrentDomain.BaseDirectory, AppPaths.DataRoot);
            }
            finally { Environment.SetEnvironmentVariable(AppPaths.DataRootEnvironmentVariable, saved); }
        }

        [Fact]
        public void DataRoot_UsesEnvironmentVariable_WithTrailingSeparator()
        {
            var saved = Environment.GetEnvironmentVariable(AppPaths.DataRootEnvironmentVariable);
            try
            {
                string root = Path.Combine(Path.GetTempPath(), "appai-data-root-test");
                Environment.SetEnvironmentVariable(AppPaths.DataRootEnvironmentVariable, root);
                Assert.Equal(root + Path.DirectorySeparatorChar, AppPaths.DataRoot);
                Assert.Equal(Path.Combine(root, "FileRepository"), AppPaths.FileRepository);
            }
            finally { Environment.SetEnvironmentVariable(AppPaths.DataRootEnvironmentVariable, saved); }
        }
    }
}
