namespace APP.LBL.DatabaseSpecific
{
    /// <summary>
    /// The catalog (database) name every generated entity mapping points at. Hosted installs keep the
    /// default "AppMasterDB"; a self-hosted single-database install sets the real database name once at
    /// startup, before the first query (the mappings are read when the first adapter is created).
    /// </summary>
    public static class AppCatalog
    {
        public const string DefaultMasterName = "AppMasterDB";

        private static string _masterName = DefaultMasterName;

        public static string MasterName
        {
            get => _masterName;
            set => _masterName = string.IsNullOrWhiteSpace(value) ? DefaultMasterName : value;
        }
    }
}
