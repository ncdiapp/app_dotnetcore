using System;
using System.IO;
using NJsonSchema.CodeGeneration;

namespace ExchangeBL
{
    /// <summary>Loads the original SQL templates from the migrated business assembly.</summary>
    internal sealed class TSqlTemplateFactory : DefaultTemplateFactory
    {
        public TSqlTemplateFactory(TSqlGeneratorSettings settings)
            : base(settings, new[] { typeof(TSqlGeneratorSettings).Assembly })
        {
        }

        protected override string GetEmbeddedLiquidTemplate(string language, string template)
        {
            var assembly = typeof(TSqlGeneratorSettings).Assembly;
            var resourceName = "APP.BL.Integration.TSql.Templates."
                + template.TrimEnd('!') + ".liquid";

            using var stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException(
                    $"Could not load embedded SQL template '{resourceName}' from '{assembly.GetName().Name}'.");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
